# Local API

A small HTTP server in Glowstick Pro, so Stream Deck, Home Assistant, OBS or a script can read the status, switch
presets and set colors and effects. Turn it on in **Settings → Local API**; the port and token are shown there.

- Loopback only: it listens on `127.0.0.1`, so nothing outside this PC can reach it.
- Every request needs the token, either as the header `X-Glowstick-Token: <token>` or as `?token=<token>`
  in the URL. Without it (or with the wrong one) you get `401`.
- Turning the token over (the "New token" button) immediately invalidates the old one.
- Bodies and replies are JSON.
- Limits: lines up to 8 KB and 64 headers (`400`), body up to 64 KB (`413`).

## Controllers

Every write below acts on **all** controllers by default. Add `?id=<controller id>` to act on one controller only
(the ids come from `GET /status`); an unknown id replies `404`. A plain press of a preset in the window, or
`POST /preset`/`/color`/`/effect` without an `id`, clears any per-controller override.

## Endpoints

### `GET /status`

```json
{
  "active": "Ocean Flow",
  "brightness": 80,
  "speed": 100,
  "controllers": [
    { "id": "xxxxxxxxxxxx", "name": "", "model": "DualSense", "battery": 76, "charging": false, "virtual": false }
  ]
}
```

### `GET /presets`

```json
[
  { "name": "Red + Blue", "category": "Solid colors" },
  { "name": "Ocean Flow", "category": "My presets" }
]
```

### `POST /preset`

```json
{ "name": "Ocean Flow" }
```

Switches to the preset with that name (case-insensitive). Replies with the same body as `/status`.
`404` if no preset has that name.

### `POST /brightness`

```json
{ "value": 80 }
```

`value` is 0–100, clamped. Replies with `/status`.

### `POST /speed`

```json
{ "value": 100 }
```

`value` is 10–400 (percent of normal animation speed), clamped. Replies with `/status`.

### `POST /color`

A solid color, applied live. It is **not** saved as a preset; selecting a preset in the window (or `POST /preset`)
puts things back.

```json
{ "r": 255, "g": 32, "b": 96 }
```

or a hex string:

```json
{ "hex": "#FF2060" }
```

`r`/`g`/`b` are 0–255 (clamped); `hex` is `#RRGGBB` (the `#` is optional). Missing or malformed color → `400`.
Replies with `/status`. Add `?id=` for one controller.

### `POST /effect`

An animated effect, applied live (also not saved as a preset).

```json
{ "effect": "gradient", "hex": "#FF2060", "hex2": "#2060FF", "speed": 150 }
```

| `effect` | Colors used | What it does |
|---|---|---|
| `solid` | `hex` | a steady color (same as `/color`) |
| `breathing` | `hex` | one color fading in and out |
| `blink` | `hex` | one color on/off |
| `gradient` | `hex`, `hex2` | fades back and forth between two colors |
| `rainbow` | — | the whole hue wheel; spread across several controllers |

- Colors are optional (`hex`/`r`,`g`,`b` for the first, `hex2` for the second); sensible defaults are used when omitted.
- `speed` is 10–400 (percent, optional, default 100) and is independent of the global `/speed`.
- Unknown `effect` → `400`. Replies with `/status`. Add `?id=` for one controller.

## Input overlay (OBS)

A page that shows one controller's buttons, sticks, triggers and touchpad live, on a transparent background. In OBS add a
**Browser** source (600 × 400) with this link — Settings → Local API → **Copy the overlay link** gives it ready.

| Request | What it returns |
|---|---|
| `GET /overlay?pad=1&skin=name&layout=ds5&triggers=0&token=…` | the page; `pad` — 1 for the first controller, as the tiles are ordered; `skin` — optional, see below; `layout` — optional, `ds4` or `ds5` draws that controller whatever is plugged in (by default the controller's own — a DualSense has its own picture, white, or black with the **Default (Black)** skin; Settings → Local API → **Overlay layout**); `triggers=0` leaves the L2 / R2 gauges out |
| `GET /input?pad=1&token=…` | the state once (JSON) |
| `GET /input/stream?pad=1&token=…` | the state ~60 times a second (Server-Sent Events) — what the page listens to |

### Skins — change the picture

The controller in the overlay is a picture you can replace. Settings → Local API → **Skins folder** opens (and fills) the folder
`%APPDATA%\Glowstick\overlay-skins`; pick a skin in **Overlay skin** and the copied link names it. **Built-in** is the white picture; **Default (Black)** is the same picture
in the dark colors of the controller test, with nothing to install.

- **`name.svg`** — your own drawing of the controller. The page moves the parts it finds by their `id`:

  | id | part |
  |---|---|
  | `b1` `b2` `b4` `b8` | d-pad up, down, left, right |
  | `b16` `b32` `b64` `b128` | square, cross, circle, triangle |
  | `b256` `b512` | L1, R1 |
  | `b4096` `b8192` | Share, Options |
  | `b16384` `b32768` | L3, R3 (the stick wells) |
  | `b65536` | PS |
  | `tp` | the touchpad (any shape; the fingers move inside its box, and it is lit by the touchpad click) |
  | `f1` `f2` | the fingers on the touchpad (circles) |
  | `L2f` `R2f` | the trigger fills (a `<rect>`; `data-w` is its full width) |
  | `Ls` `Rs` | the sticks (circles; `data-travel` is how far they move, default 20) |
  | `bar` | the light bar (its `fill` follows the light's color) |

  A part you leave out is simply not animated. The root `<svg>` needs a `viewBox`. `default.svg` in the folder is the built-in
  picture — start from it. A pressed button gets the class `on`.
- **`name.css`** — only colors and looks, over the built-in picture or your SVG: the classes `k` (a part), `on` (a pressed part),
  `s` (a button's symbol), `cap` (a stick), `fill` (a trigger fill), `dot`, `body`, `t` (labels), `off` (no controller).

Skins are plain files, so they can be shared. Because a skin comes from anyone, Glowstick cleans it before serving: scripts,
event handlers, embedded pages and links to other sites are removed, and the page only lets its own script run.

## Example

```bash
# turn every controller red
curl -s http://127.0.0.1:7777/color \
  -H "X-Glowstick-Token: <token>" -H "Content-Type: application/json" \
  -d "{\"hex\":\"#FF0000\"}"

# a breathing purple on one controller
curl -s "http://127.0.0.1:7777/effect?id=xxxxxxxxxxxx" \
  -H "X-Glowstick-Token: <token>" -H "Content-Type: application/json" \
  -d "{\"effect\":\"breathing\",\"hex\":\"#A020F0\",\"speed\":120}"
```
