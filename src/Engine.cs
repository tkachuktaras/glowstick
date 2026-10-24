// Engine: finding controllers, light bar animation, game mode (virtual DS4 + hiding the real ones),
// plus everything layered on top of a preset: notification flashes, battery display, idle dimming, hotkeys, BT auto-off.
// Controller order and names are tied to the MAC — they don't change depending on
// whether the controller was connected over USB or BT, or in what sequence.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using Nefarius.ViGEm.Client;

namespace Glowstick
{
    public class ControllerInfo
    {
        public string Id, Kind, Model, Name, OwnPreset, Warning, Output; public Color Color; public bool Virtual;
        public int Rate, Battery; public bool Charging; public double HoursLeft, HoursToFull, Brightness;
        public bool WeakLink; public int WorstGapMs;   // Bluetooth link losing reports (PadHealth.LinkMeter)
        public double DriftL = -1, DriftR = -1;          // where the sticks rest, fraction of the throw; -1 — not known yet
    }

    // Settings of a specific controller (by MAC): its name. Preset, Output and Brightness are what versions before profiles kept
    // here — read from settings.json only for the Pro module to move them into the controller's profile, and kept otherwise.
    public class PadConfig { public string Name = "", Preset = "", Output = ""; public double Brightness = 1.0; }

    public static class Engine
    {
        public static readonly List<Preset> BuiltIn = PresetLib.Build();
        static volatile List<Preset> presets = new List<Preset>(BuiltIn);
        // Custom + built-in presets. The list is never changed in place — it's replaced as a whole (ReplacePresets)
        public static List<Preset> Presets { get { return presets; } }
        // Changed by the UI, the hotkeys (light bar thread) and the local API; read every frame — hence Volatile
        static double brightness = 1.0, speed = 1.0;
        public static double Brightness { get { return Volatile.Read(ref brightness); } set { Volatile.Write(ref brightness, value); } }
        public static double Speed { get { return Volatile.Read(ref speed); } set { Volatile.Write(ref speed, value); } }
        public static volatile int PresetIndex;
        public static int BtPollMs = 0;
        public static bool IsAdmin;

        // Controller order (IDs; also remembers ones not connected right now) and per-controller settings. Under Lock.
        public static readonly List<string> Order = new List<string>();
        public static readonly Dictionary<string, PadConfig> Pads = new Dictionary<string, PadConfig>();

        // The Default profile's settings (the only ones in the free build)
        public static readonly PadSettings Defaults = new PadSettings();   // light bar and power; a Pro profile can bring its own
        public static volatile bool Hotkeys = true, TouchMouse, DesktopMode;
        // Desktop mode drives the PC only with no game in front: nothing fullscreen, no game profile running (Pro)
        public static bool DesktopActive { get { return DesktopMode && !Fullscreen.App && (Pro.GameRunning == null || !Pro.GameRunning()); } }
        public static TouchConfig Touch = new TouchConfig();   // touchpad-as-mouse behaviour (a Pro profile can bring its own)

        // The light bar and power settings a controller follows: its Pro profile's own ones, else the Default profile's
        internal static PadSettings SettingsOf(string id)
        {
            PadSettings s = Pro.PadSettingsFor != null ? Pro.PadSettingsFor(id) : null;
            return s ?? Defaults;
        }

        static readonly Stopwatch clock = Stopwatch.StartNew();
        public static long Ms { get { return clock.ElapsedMilliseconds; } }
        public static double MsExact { get { return clock.ElapsedTicks * 1000.0 / Stopwatch.Frequency; } }
        static readonly ConcurrentQueue<KeyValuePair<Controller, HotAction>> hotkeys = new ConcurrentQueue<KeyValuePair<Controller, HotAction>>();

        // Minimum interval between light bar packets so the Bluetooth link isn't flooded (rumble goes without delay)
        const int MinSendMsUsb = 15, MinSendMsBt = 40, KeepAliveMs = 1500;

        static readonly List<Controller> Devices = new List<Controller>();   // sorted by Order
        internal static readonly object Lock = new object();
        static Thread worker;
        static volatile bool running, rescanRequested, modeDirty;
        static double T;
        static ViGEmClient client;
        static bool clientTried;
        static bool notLoaded;   // the drivers are installed but not loaded (just installed — waiting for a reboot)
        static volatile string status = "";

        public static string Status { get { return status; } }

        // Game mode is always on; it works only with administrator rights and both drivers
        static bool GameModeActive { get { return IsAdmin && client != null && HidHide.Installed; } }
        // Game mode works (the UI shows a warning card otherwise); "unavailable" states are visible in Status
        public static bool GameModeWorking { get { return Showcase.On || GameModeActive && !notLoaded; } }

        public static void Start()
        {
            if (running) return;
            running = true;
            worker = new Thread(Loop); worker.IsBackground = true; worker.Name = "lights"; worker.Start();
            if (!Showcase.On) Fullscreen.Start();   // the showcase has no game to notice, nor a game profile to switch
        }

        public static void Stop()
        {
            running = false;
            Fullscreen.Stop();
            if (worker != null) worker.Join(3000);
            XboxSource.Stop();
            // Closing: controllers go back to the standard player color (as on a PS4 — 1 blue, 2 red, 3 green, 4 pink), not the last preset's
            Controller[] arr; lock (Lock) arr = Devices.ToArray();
            int[] players = { 0x0030FF, 0xFF0000, 0x00FF00, 0xFF0080 };
            for (int i = 0; i < arr.Length; i++)
            {
                Rgb c = Rgb.Hex(players[i % players.Length]);
                try { arr[i].Send((int)c.R, (int)c.G, (int)c.B); } catch { }
            }
            ReleaseAll();
            if (IsAdmin && HidHide.Installed) HidHide.Release();
            if (client != null) { try { client.Dispose(); } catch { } client = null; }
        }

        public static void Rescan() { rescanRequested = true; }

        // After installing drivers — reconnect to ViGEmBus and restart game mode
        public static void DriversChanged() { clientTried = false; modeDirty = true; }

        public static void SetPreset(int index)
        {
            List<Preset> ps = Presets;
            if (index >= 0 && index < ps.Count && ps[index].Locked) return;   // a Pro preset without Pro is shown, never applied
            lock (Lock) { apiGlobal = null; foreach (Controller d in Devices) { d.ApiPreset = null; if (d.OwnPreset == null) { d.FadeFrom = d.Current; d.Fade = 0; } } }
            PresetIndex = index;
        }

        // ---------- live override through the local API (Pro): a solid color or an effect, not saved as a preset ----------
        static volatile Preset apiGlobal;   // for every controller without its own API override; null — none

        // id null/"" — all controllers (global); otherwise just that one. preset null — clear the override (back to presets).
        public static void SetApiPreset(string id, Preset preset)
        {
            lock (Lock)
            {
                if (string.IsNullOrEmpty(id)) { apiGlobal = preset; foreach (Controller d in Devices) { d.ApiPreset = null; d.FadeFrom = d.Current; d.Fade = 0; } }
                else foreach (Controller d in Devices) if (d.Id == id) { d.ApiPreset = preset; d.FadeFrom = d.Current; d.Fade = 0; }
            }
        }

        // A new preset list (a custom one was added/changed/deleted). The preset named select stays selected.
        public static void ReplacePresets(List<Preset> list, string select)
        {
            int idx = list.FindIndex(p => p.Name == select);
            presets = list;
            if (idx >= 0) PresetIndex = idx; else SetPreset(0);
        }

        // ---------- order and per-controller settings ----------
        static PadConfig Config(string id)
        {
            PadConfig c;
            if (!Pads.TryGetValue(id, out c)) { c = new PadConfig(); Pads[id] = c; }
            return c;
        }

        static void SortDevices()
        {
            Devices.Sort((x, y) => Order.IndexOf(x.Id).CompareTo(Order.IndexOf(y.Id)));
            for (int k = 0; k < Devices.Count; k++) Devices[k].Player = k + 1;
        }

        // Drag and drop: put a controller at place `index` among the connected ones
        public static void MoveTo(string id, int index)
        {
            lock (Lock)
            {
                List<string> connected = Devices.ConvertAll(d => d.Id);
                if (!Reorder(Order, connected, id, index)) return;
                SortDevices();
            }
            Settings.Save();
        }

        // The connected controllers keep the slots they have in `order` (ones not connected now stay where they are);
        // within those slots `id` moves to place `index`. False — nothing changed.
        internal static bool Reorder(List<string> order, List<string> connected, string id, int index)
        {
            int k = connected.IndexOf(id);
            if (k < 0) return false;
            index = Math.Max(0, Math.Min(connected.Count - 1, index));
            if (index == k) return false;
            List<int> slots = connected.ConvertAll(c => order.IndexOf(c));
            if (slots.Contains(-1)) return false;
            slots.Sort();
            List<string> moved = new List<string>(connected);
            moved.RemoveAt(k);
            moved.Insert(index, id);
            for (int j = 0; j < slots.Count; j++) order[slots[j]] = moved[j];
            return true;
        }

        public static void SetPadName(string id, string name)
        {
            lock (Lock) Config(id).Name = (name ?? "").Trim();
            Settings.Save();
        }

        // The tile menu's shortcuts below change the controller's profile (Pro: Pro.EditPadSettings gives the settings to
        // change — a controller on the Default profile gets a profile of its own first). The light bar loop applies them.
        static PadSettings Editable(string id) { return Pro.EditPadSettings != null ? Pro.EditPadSettings(id) : null; }

        // What games see this controller as: "Xbox" — virtual Xbox 360, else virtual DualShock 4. Switches the virtual pad live.
        public static void SetPadOutput(string id, string kind)
        {
            PadSettings s = Editable(id);
            if (s == null) return;
            s.Output = kind == "Xbox" ? "Xbox" : "";
            Settings.Save();
        }

        // A controller's own brightness multiplier (0.1 .. 1.0), on top of the global brightness — Pro.
        // save false — a slider being dragged: it saves when let go
        public static void SetPadBrightness(string id, double value, bool save = true)
        {
            PadSettings s = Editable(id);
            if (s == null) return;
            s.Brightness = Math.Max(0.1, Math.Min(1.0, value));
            if (save) Settings.Save();
        }

        // A controller's own preset; null or "" — same as everyone
        public static void SetPadPreset(string id, string preset)
        {
            Preset p = string.IsNullOrEmpty(preset) ? null : Presets.Find(x => x.Name == preset);
            if (p != null && p.Locked) return;   // shown with a lock in the menus, never applied
            PadSettings s = Editable(id);
            if (s == null) return;
            s.Preset = preset ?? "";
            lock (Lock) foreach (Controller d in Devices) if (d.Id == id) d.ApiPreset = null;
            Settings.Save();
        }

        public static ControllerInfo[] Snapshot()
        {
            lock (Lock)
            {
                int n = Devices.Count; ControllerInfo[] r = new ControllerInfo[n];
                for (int k = 0; k < n; k++)
                {
                    Controller d = Devices[k];
                    PadConfig cfg;
                    Pads.TryGetValue(d.Id, out cfg);
                    r[k] = new ControllerInfo
                    {
                        Id = d.Id, Kind = d.Bluetooth ? "Bluetooth" : "USB", Model = d.Model, Name = cfg != null ? cfg.Name : "",
                        OwnPreset = d.OwnPreset, Output = d.OutputKind, Color = d.Out.ToColor(), Virtual = d.Virtual, Rate = d.ReportRate,
                        Battery = d.Battery, Charging = d.Charging, HoursLeft = d.HoursLeft, HoursToFull = d.HoursToFull, Brightness = d.PadBrightness,
                        WeakLink = d.WeakLink, WorstGapMs = d.WorstGapMs, DriftL = d.DriftL, DriftR = d.DriftR,
                        Warning = d.NoVirtual ? Lang.T("hidden, but the virtual pad wasn't created — games don't see it")
                            : GameModeActive && !d.Hidden ? Lang.T("games see it directly (couldn't hide it)")
                            : d.WeakLink ? Lang.F("weak Bluetooth link: input arrives late (gaps up to {0} ms) — move it closer to the PC's Bluetooth adapter", d.WorstGapMs)
                            : null
                    };
                }
                return r;
            }
        }

        // In the same order as the tiles in the window
        internal static Controller[] Controllers()
        {
            lock (Lock) return Devices.ToArray();
        }

        // Display name: its own or “Controller N”
        public static string DisplayName(ControllerInfo c, int index)
        {
            return c != null && !string.IsNullOrEmpty(c.Name) ? c.Name : Lang.F("Controller {0}", index + 1);
        }

        // The XInput slots our own virtual Xbox 360 pads hold (the Xbox source must not read them back)
        internal static HashSet<int> OwnXInputSlots()
        {
            HashSet<int> s = new HashSet<int>();
            foreach (Controller c in Controllers()) { int k = c.XInputSlot; if (k >= 0) s.Add(k); }
            return s;
        }

        // Called from the controller's read thread — the action itself runs in the light bar loop
        internal static void Hotkey(Controller c, HotAction a) { hotkeys.Enqueue(new KeyValuePair<Controller, HotAction>(c, a)); }

        // A DualSense's Mute button was pressed (read thread): with its Mute light on "mic" it switches the PC's microphone (Pro)
        static readonly ConcurrentQueue<Controller> mutes = new ConcurrentQueue<Controller>();
        internal static void MutePressed(Controller c) { mutes.Enqueue(c); }

        // The Mute light (Pro): what the profile chose it to show; -1 — left alone
        internal static int MuteLight(PadSettings st, Controller d)
        {
            if (!Pro.Unlocked) return -1;
            switch (st.MuteLed)
            {
                case "mic": return Mic.Muted ? 1 : 0;
                case "battery": return d.Battery >= 0 && d.Battery <= 20 && !d.Charging ? 1 : 0;
                case "touch": return TouchMouse ? 1 : 0;
                case "desktop": return DesktopActive ? 1 : 0;
                default: return -1;
            }
        }

        // A few short color flashes (notification)
        internal static void Flash(Controller c, Rgb color, int blinks)
        {
            if (!SettingsOf(c.Id).NotifyFlash) return;
            c.NotifyColor = color; c.NotifyStart = Ms; c.NotifyUntil = Ms + blinks * 400;
        }

        public static void Flash(string id, Rgb color, int blinks)
        {
            foreach (Controller c in Controllers()) if (c.Id == id) Flash(c, color, blinks);
        }

        // Find a controller: it rumbles and flashes white (always — even with notification flashes off)
        public static void Find(string id)
        {
            foreach (Controller c in Controllers())
            {
                if (c.Id != id) continue;
                Controller pad = c;
                pad.NotifyColor = Rgb.Hex(0xFFFFFF); pad.NotifyStart = Ms; pad.NotifyUntil = Ms + 6 * 400;
                try { pad.TestRumble(200, 255); } catch { }
                ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(700); try { pad.TestRumble(0, 0); } catch { } });
            }
        }

        // Who is who: one after another, every controller blinks its number — the 1st once, the 2nd twice… — in its PS4 player
        // color, with a pause between them so the count is easy to follow
        public static void Identify()
        {
            Controller[] arr = Controllers();
            int[] players = { 0x0030FF, 0xFF0000, 0x00FF00, 0xFF0080 };
            long at = Ms;
            for (int k = 0; k < arr.Length; k++)
            {
                arr[k].NotifyColor = Rgb.Hex(players[k % players.Length]);
                arr[k].NotifyStart = at; arr[k].NotifyUntil = at + (k + 1) * 400;
                at = arr[k].NotifyUntil + 800;
            }
        }

        // How often a DualShock 4 reports over Bluetooth: 0 — as fast as it goes, else every N ms. Applies with the next packet.
        public static void SetBtPollMs(int ms)
        {
            BtPollMs = Math.Max(0, Math.Min(16, ms));
            foreach (Controller c in Controllers()) c.BtPollMs = BtPollMs;
            Settings.Save();
        }

        public static void ShowBattery(string id)
        {
            foreach (Controller c in Controllers()) if (c.Id == id) c.BatteryShowUntil = Ms + 3000;
        }

        public static void Disconnect(string id)
        {
            foreach (Controller c in Controllers())
                if (c.Id == id && c.Bluetooth) { ulong addr = c.BtAddress; ThreadPool.QueueUserWorkItem(_ => BtRadio.Disconnect(addr)); }
        }

        static void ReleaseAll()
        {
            Controller[] arr;
            lock (Lock) { arr = Devices.ToArray(); Devices.Clear(); }
            foreach (Controller d in arr) d.Dispose();
        }

        static void UpdateStatus()
        {
            string log;   // the log is always in English; the status is shown in the app's language
            if (!IsAdmin) { status = Lang.T("Game mode unavailable: the app is running without administrator rights."); log = "no game mode: not admin"; }
            else if (Drivers.RebootPending) { status = Lang.T("Game mode unavailable: drivers are still being removed — restart the computer."); log = "no game mode: drivers being removed, restart pending"; }
            else if (notLoaded || client == null && Drivers.AllInstalled)
            { status = Lang.T("Game mode unavailable: restart the computer to finish installing the drivers."); log = "no game mode: drivers installed, restart pending"; }
            else if (client == null) { status = Lang.T("Game mode unavailable: the ViGEmBus driver was not found."); log = "no game mode: ViGEmBus not found"; }
            else if (!HidHide.Installed) { status = Lang.T("Game mode unavailable: the HidHide driver was not found."); log = "no game mode: HidHide not found"; }
            else { status = Lang.F("Game mode: games see a virtual {0}, the real controller is hidden.", "DualShock 4"); log = "game mode on"; }
            Log.Info("status: " + log);
        }

        static void ConnectClient()
        {
            clientTried = true;
            try { client = new ViGEmClient(); }
            catch (Exception e) { client = null; Log.Error("ViGEmClient", e); }
        }

        static void Loop()
        {
            if (Showcase.On) StartShowcase();
            else
            {
                if (IsAdmin && !clientTried) ConnectClient();
                UpdateStatus();
            }

            Stopwatch sw = Stopwatch.StartNew();
            double last = 0, lastScan = -100, lastRate = 0;
            while (running)
            {
                // One bad frame (a preset, a Pro hook, a driver call that throws) must not end this thread: the light bars would
                // freeze, and an unhandled exception on a thread takes the whole app down
                try
                {
                double now = sw.Elapsed.TotalSeconds, dt = Math.Min(0.2, now - last); last = now;
                if (modeDirty)
                {
                    modeDirty = false;
                    notLoaded = false;
                    ReleaseAll();
                    if (IsAdmin && client == null && !clientTried) ConnectClient();
                    if (!GameModeActive && IsAdmin && HidHide.Installed) HidHide.Release();
                    UpdateStatus();
                    lastScan = -100;
                }
                if (!Showcase.On && (rescanRequested || now - lastScan > 2))
                {
                    rescanRequested = false; lastScan = now;
                    try { DoRescan(); } catch (Exception e) { Log.Error("rescan", e); }
                    try { XboxSource.Ensure(client, XboxSource.Enabled && Pro.Unlocked && GameModeActive && !notLoaded); } catch (Exception e) { Log.Error("Xbox source", e); }
                }
                if (now - lastRate >= 1)
                {
                    lastRate = now;
                    lock (Lock) foreach (Controller d in Devices) d.TickRate();
                }
                T += dt * Speed;

                KeyValuePair<Controller, HotAction> hk;
                while (hotkeys.TryDequeue(out hk)) try { DoHotkey(hk.Key, hk.Value); } catch (Exception e) { Log.Error("hotkey", e); }
                Controller mp;
                while (mutes.TryDequeue(out mp)) try { if (Pro.Unlocked && SettingsOf(mp.Id).MuteLed == "mic") Mic.Toggle(); } catch (Exception e) { Log.Error("mute", e); }

                Controller[] arr; lock (Lock) arr = Devices.ToArray();
                List<Preset> ps = Presets;
                Preset global = ps[Math.Max(0, Math.Min(PresetIndex, ps.Count - 1))];
                long ms = sw.ElapsedMilliseconds, nowMs = Ms;
                // Each controller's preset — most specific wins: this pad's API override, then its own preset, then a global API
                // override, then the chosen preset. A controller on a preset of its own plays it as if it were the only one
                // (0 of 1: every color); the others share the global one and are numbered among themselves (1st, 2nd, …)
                Preset[] chosen = new Preset[arr.Length];
                PadSettings[] sts = new PadSettings[arr.Length];
                bool[] alone = new bool[arr.Length];
                for (int i = 0; i < arr.Length; i++)
                {
                    Controller d = arr[i];
                    sts[i] = SettingsOf(d.Id);
                    try { Follow(d, sts[i]); } catch (Exception e) { Controller.LoopFault("profile of " + d.Id, e); }
                    string own = d.OwnPreset;
                    Preset named = own != null ? ps.Find(x => x.Name == own) : null;
                    Preset pr = d.ApiPreset ?? named;
                    alone[i] = pr != null;
                    pr = pr ?? apiGlobal ?? global;
                    if (pr.Locked) pr = ps.Find(x => !x.Locked) ?? pr;   // e.g. saved by Pro, then Pro was locked
                    chosen[i] = pr;
                }
                int[] slot = new int[arr.Length];
                int shared = Slots(alone, slot);
                for (int i = 0; i < arr.Length; i++)
                {
                    Controller d = arr[i];
                    if (d.Dead) { Remove(d); continue; }
                    try
                    {
                    Live.Cur = d;
                    Live.Pad = d.CopyLast(lastRaw) ? Pad.Parse(lastRaw) : new Pad { LX = 128, LY = 128, RX = 128, RY = 128 };
                    PadSettings st = sts[i];
                    Preset pr = chosen[i];
                    Live.Tune = Pro.Unlocked ? PresetTunes.Get(pr.Name) : null;   // an own preset's music settings
                    Rgb c;
                    try { c = (slot[i] < 0 ? pr.Fn(T, 0, 1) : pr.Fn(T, slot[i], shared)).Clamp(); } catch { c = new Rgb(0, 0, 0); }
                    d.Fade = Math.Min(1, d.Fade + dt / 0.4);
                    if (d.Fade < 1) c = Rgb.Lerp(d.FadeFrom, c, PresetLib.Smooth(d.Fade));
                    int gl = GameLightOf(d, nowMs);
                    if (gl >= 0) c = Rgb.Hex(gl);   // the game's own light bar beats the preset (health, chases, team colors)
                    else if (d.WasGameLit) { d.FadeFrom = d.Current; d.Fade = 0; }
                    d.WasGameLit = gl >= 0;
                    d.Current = c;
                    c = Overlays(d, st, c, nowMs, dt);
                    Rgb o = c.Mul(Brightness * d.Dim * d.PadBrightness).Clamp(); d.Out = o;
                    int r = (int)Math.Round(o.R), g = (int)Math.Round(o.G), b = (int)Math.Round(o.B);
                    long since = ms - d.LastSendMs;
                    bool changed = r != d.LR || g != d.LG || b != d.LB;
                    if ((changed && since >= (d.Bluetooth ? MinSendMsBt : MinSendMsUsb)) || since > KeepAliveMs)
                    {
                        if (d.Send(r, g, b)) { d.LastSendMs = ms; d.Fails = 0; }
                        else if (++d.Fails > 20) { Log.Info("controller stopped answering: " + d.Id); Remove(d); }
                    }
                    }
                    catch (Exception e) { Controller.LoopFault("light bar " + d.Id, e); }   // this controller's frame only
                }
                Live.Cur = null;
                Thread.Sleep(arr.Length == 0 ? 50 : 10);   // nothing connected: nothing to animate
                }
                catch (Exception e) { Live.Cur = null; Controller.LoopFault("lights", e); Thread.Sleep(50); }
            }
        }

        static readonly byte[] lastRaw = new byte[63];

        // Show what the game does with the light bar of the virtual DualShock 4 (Settings → General)
        public static bool GameLight = true;

        // The light bar color the game set for this controller as 0xRRGGBB, or -1 — it sets none (or quit, or the option is off)
        internal static int GameLightOf(Controller d, long now)
        {
            int g = d.GameLight;
            return GameLight && g >= 0 && now - d.GameLightMs < Controller.GameLightHoldMs ? g : -1;
        }

        // Numbers the controllers for their presets: one on a preset of its own gets -1 (it plays as 0 of 1); the others are
        // numbered 0, 1, … among themselves. Returns how many share the global preset.
        internal static int Slots(bool[] alone, int[] slot)
        {
            int shared = 0;
            for (int i = 0; i < alone.Length; i++) slot[i] = alone[i] ? -1 : shared++;
            return shared;
        }

        // The showcase mode's made-up controllers instead of the real ones (never scanned, hidden or given a virtual pad)
        static void StartShowcase()
        {
            status = Lang.F("Game mode: games see a virtual {0}, the real controller is hidden.", "DualShock 4");
            foreach (Controller c in Showcase.Controllers())
            {
                PadSettings st = SettingsOf(c.Id);
                if (st.Output == "Xbox") c.OutputKind = "Xbox";
                c.PadBrightness = st.Brightness; c.PlayerLeds = st.PlayerLeds;
                if (st.Preset != "") c.OwnPreset = st.Preset;
                lock (Lock)
                {
                    if (!Order.Contains(c.Id)) Order.Add(c.Id);
                    Devices.Add(c);
                    SortDevices();
                }
            }
        }

        // A controller takes on its profile's light bar settings every frame, so a game or a profile switch applies at once:
        // a new own preset fades in, the virtual pad becomes the other kind when the output changes
        static void Follow(Controller d, PadSettings st)
        {
            if (d.DualSense)
            {
                int mute = MuteLight(st, d);
                d.HapticRumble = Pro.Unlocked && st.HapticRumble;
                if (mute != d.MuteLed) { d.MuteLed = mute; d.LR = -1; }   // a new packet goes out at once
            }
            string own = st.Preset != "" ? st.Preset : null;
            if (own != d.OwnPreset) { d.FadeFrom = d.Current; d.Fade = 0; d.OwnPreset = own; }
            d.PadBrightness = Math.Max(0.1, Math.Min(1.0, st.Brightness));
            d.PlayerLeds = st.PlayerLeds;
            string kind = st.Output == "Xbox" ? "Xbox" : "DS4";
            if (kind != d.OutputKind) d.SwitchOutput(kind);
        }

        // On top of the preset: battery display (PS + ✕), button flashes, notifications; idle dimming and auto-off
        public const long ChargeIdleMs = 30000;   // the charge display starts after this long untouched on the charger

        static Rgb Overlays(Controller d, PadSettings st, Rgb c, long now, double dt)
        {
            // On the charger and put down: the light bar shows the charge filling up (dim green when full) — never over a game
            bool charge = st.ChargeShow && d.Charging && d.Battery >= 0 && now - d.LastActiveMs > ChargeIdleMs;
            if (charge) c = PresetLib.ChargeFill(d.Battery, now / 1000.0);
            if (now < d.BatteryShowUntil) c = PresetLib.BatteryColor(d.Battery, d.Charging, T);
            if (now >= d.NotifyStart && now < d.NotifyUntil && ((now - d.NotifyStart) / 200) % 2 == 0) c = d.NotifyColor;   // a flash can be due later (who is who)

            long idle = now - d.LastActiveMs;
            bool dim = st.IdleDimMin > 0 && idle > st.IdleDimMin * 60000L && now >= d.NotifyUntil && !charge;
            d.Dim = dim ? Math.Max(0, d.Dim - dt / 1.5) : Math.Min(1, d.Dim + dt / 0.15);
            if (d.Bluetooth && st.IdleOffMin > 0 && idle > st.IdleOffMin * 60000L && !d.IdleOff)
            {
                d.IdleOff = true;   // the controller will disappear — DoRescan removes it
                ulong addr = d.BtAddress;
                ThreadPool.QueueUserWorkItem(_ => BtRadio.Disconnect(addr));
            }
            return c;
        }

        // The next / previous preset that isn't locked (PS + ←/→ skips Pro presets without Pro)
        internal static int NextUnlocked(List<Preset> ps, int from, int step)
        {
            int k = from;
            for (int tries = 0; tries < ps.Count; tries++)
            {
                k = ((k + step) % ps.Count + ps.Count) % ps.Count;
                if (!ps[k].Locked) return k;
            }
            return from;
        }

        static void DoHotkey(Controller d, HotAction a)
        {
            if (a == HotAction.PrevPreset || a == HotAction.NextPreset)
            {
                int step = a == HotAction.NextPreset ? 1 : -1;
                List<Preset> ps = Presets;
                string own = d.OwnPreset;
                int cur = own != null ? ps.FindIndex(p => p.Name == own) : -1;
                int next = NextUnlocked(ps, cur >= 0 ? cur : PresetIndex, step);
                if (cur >= 0) SetPadPreset(d.Id, ps[next].Name);
                else { SetPreset(next); Settings.Save(); }
            }
            if (a == HotAction.Brighter || a == HotAction.Dimmer)
            {
                Brightness = Math.Max(0.1, Math.Min(1, Math.Round(Brightness * 10 + (a == HotAction.Brighter ? 1 : -1)) / 10));
                Settings.Save();
            }
            if (a == HotAction.ShowBattery) d.BatteryShowUntil = Ms + 3000;
            if (a == HotAction.TouchMouse)
            {
                TouchMouse = !TouchMouse;
                d.NotifyColor = TouchMouse ? Rgb.Hex(0x00FF40) : Rgb.Hex(0xFF0000);   // confirmation — always, even with notifications off
                d.NotifyStart = Ms; d.NotifyUntil = Ms + 800;
                Settings.Save();
            }
            if (a == HotAction.DesktopMode)
            {
                DesktopMode = !DesktopMode;
                d.NotifyColor = DesktopMode ? Rgb.Hex(0x00C8FF) : Rgb.Hex(0xFF0000);   // confirmation — always, even with notifications off
                d.NotifyStart = Ms; d.NotifyUntil = Ms + 800;
                Settings.Save();
            }
            if (a == HotAction.Keyboard) Shell.ToggleOnScreenKeyboard();
            if (a == HotAction.TurnOff && d.Bluetooth)
            {
                ulong addr = d.BtAddress;
                ThreadPool.QueueUserWorkItem(_ => BtRadio.Disconnect(addr));
            }
        }

        static void Remove(Controller d)
        {
            lock (Lock) { Devices.Remove(d); SortDevices(); }
            d.Dispose();
        }

        static bool IsSupported(string p)
        {
            p = p.ToLowerInvariant();
            if (!p.Contains("vid_054c") && !p.Contains("vid&0002054c")) return false;
            foreach (string id in DualShock4Wire.Pids) if (p.Contains("pid_" + id) || p.Contains("pid&" + id)) return true;
            foreach (string id in Controller.DualSensePids) if (p.Contains("pid_" + id) || p.Contains("pid&" + id)) return true;
            return false;
        }

        public enum Dup { Replace, Skip }

        // The same controller connected twice (a Bluetooth-paired pad plugged in with a cable): USB wins.
        // Replace — the new connection replaces the active one; Skip — the new one waits.
        public static Dup Duplicate(bool activeBluetooth, bool newBluetooth) { return activeBluetooth && !newBluetooth ? Dup.Replace : Dup.Skip; }

        // Second connections of controllers already in use (device path → MAC). Not opened while the other one is there;
        // when it goes away (cable unplugged), the waiting one is opened on the next scan.
        static readonly Dictionary<string, string> standby = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Connected controllers the free version leaves alone (paths); shown on the tiles as "more controllers — in Pro"
        static readonly HashSet<string> overLimit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static int OverLimit { get { return overLimit.Count; } }

        // Slow things (HidHide, device restart, pad connection) — outside the lock so the UI doesn't stall.
        static void DoRescan()
        {
            List<HidDeviceEntry> found = new List<HidDeviceEntry>();
            foreach (HidDeviceEntry e in Native.EnumerateHid())
                if (IsSupported(e.Path) && !Native.IsOnViGEmBus(e.DevInst)) found.Add(e);
            found.Sort((x, y) => string.Compare(x.Path, y.Path, StringComparison.OrdinalIgnoreCase));

            List<Controller> gone = new List<Controller>();
            HashSet<string> have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (Lock)
            {
                for (int k = Devices.Count - 1; k >= 0; k--)
                {
                    bool present = false;
                    foreach (HidDeviceEntry e in found) if (e.Path == Devices[k].Path) present = true;
                    if (!present) { gone.Add(Devices[k]); Devices.RemoveAt(k); }
                    else have.Add(Devices[k].Path);
                }
                if (gone.Count > 0) SortDevices();
            }
            foreach (Controller d in gone) { Log.Info("disconnected: " + d.Model + " " + d.Id); d.Dispose(); }

            // Forget waiting connections that disappeared or whose controller is no longer connected otherwise
            List<string> drop = new List<string>();
            foreach (KeyValuePair<string, string> kv in standby)
            {
                bool there = found.Exists(e => string.Equals(e.Path, kv.Key, StringComparison.OrdinalIgnoreCase));
                bool active;
                lock (Lock) active = Devices.Exists(d => d.Id == kv.Value);
                if (!there || !active) drop.Add(kv.Key);
            }
            foreach (string p in drop) standby.Remove(p);
            // Controllers over the free limit: forget the ones that disappeared, and all of them once there's room again
            int active0;
            lock (Lock) active0 = Devices.Count;
            if (active0 < Pro.MaxControllers) overLimit.Clear();
            else foreach (string p in new List<string>(overLimit)) if (!found.Exists(e => string.Equals(e.Path, p, StringComparison.OrdinalIgnoreCase))) overLimit.Remove(p);

            bool virt = GameModeActive;
            foreach (HidDeviceEntry e in found)
            {
                if (have.Contains(e.Path) || standby.ContainsKey(e.Path) || overLimit.Contains(e.Path)) continue;
                // Free version: one controller. A further one is left alone — not lit, not hidden from games — unless it's
                // the same controller over the other connection (USB + Bluetooth), which the usual duplicate rule handles.
                int activeNow;
                lock (Lock) activeNow = Devices.Count;
                if (activeNow >= Pro.MaxControllers)
                {
                    Controller probe = Controller.Open(e);
                    if (probe == null) continue;
                    Controller same;
                    lock (Lock) same = Devices.Find(d => d.Id == probe.Id);
                    bool replaces = same != null && Duplicate(same.Bluetooth, probe.Bluetooth) == Dup.Replace;
                    probe.Dispose();
                    if (!replaces)
                    {
                        if (same != null) standby[e.Path] = probe.Id;
                        else { overLimit.Add(e.Path); Log.Info("controller " + probe.Id + " left alone: the free version drives one controller"); }
                        continue;
                    }
                }
                bool hiddenOk = false;
                if (virt && e.InstanceId != null)
                {
                    int h = HidHide.Hide(e.InstanceId);
                    if (h == HidHide.NewlyHidden) { HidHide.RestartDevice(e.InstanceId); continue; }   // will reappear already hidden
                    hiddenOk = h == HidHide.AlreadyHidden;
                    // The device was restarted, but the HidHide filter didn't attach — games would see both the real controller
                    // and the virtual one (double input). No virtual pad until a reboot.
                    if (hiddenOk && !Drivers.Running("HidHide"))
                    {
                        hiddenOk = false;
                        if (!notLoaded) { notLoaded = true; Log.Info("HidHide is installed but not loaded"); UpdateStatus(); }
                    }
                }
                Controller c = Controller.Open(e);
                if (c == null) continue;
                Controller twin;
                lock (Lock) twin = Devices.Find(d => d.Id == c.Id);
                if (twin != null)
                {
                    if (Duplicate(twin.Bluetooth, c.Bluetooth) == Dup.Skip)
                    {
                        standby[e.Path] = c.Id;
                        Log.Info("second connection of " + c.Id + " (" + (c.Bluetooth ? "BT" : "USB") + ") waits — the other one is in use");
                        c.Dispose();
                        continue;
                    }
                    lock (Lock) { Devices.Remove(twin); SortDevices(); }
                    standby[twin.Path] = twin.Id;
                    Log.Info(twin.Id + ": USB connected — Bluetooth connection waits");
                    twin.Dispose();
                }
                c.BtPollMs = BtPollMs;
                PadSettings st = SettingsOf(c.Id);   // the virtual pad is created as the right kind from the start
                if (st.Output == "Xbox") c.OutputKind = "Xbox";
                c.PadBrightness = st.Brightness; c.PlayerLeds = st.PlayerLeds;
                if (st.Preset != "") c.OwnPreset = st.Preset;
                try { c.Start(hiddenOk ? client : null); } catch (Exception ex) { Log.Error("start " + c.Id, ex); }
                c.Hidden = hiddenOk;
                c.NoVirtual = hiddenOk && !c.Virtual;
                Log.Info("connected: " + c.Model + " " + (c.Bluetooth ? "BT" : "USB") + " " + c.Id + (c.Virtual ? " (virtual pad)" : "") + (c.NoVirtual ? " (NO virtual pad)" : ""));
                lock (Lock)
                {
                    if (!Order.Contains(c.Id)) Order.Add(c.Id);
                    Devices.Add(c);
                    SortDevices();
                }
                c.Send(0, 0, 0);   // first output packet: a BT controller switches to full reports, a DualSense stops its blue animation
                Flash(c, Rgb.Hex(0xFFFFFF), 3);   // a freshly connected controller blinks white
            }
        }
    }
}
