<p align="center">
  <img src="images/icon.png" alt="FrenzyTweaks Icon" width="128" height="128" />
</p>

<h1 align="center">FrenzyTweaks</h1>

<p align="center">
  <strong>Modular All-in-One FFXIV QoL &amp; Performance Suite — RAM/VRAM Ultra-Potato Optimizer, Allied Societies &amp; Keybound Brawler</strong><br/>
  Cut RAM &amp; VRAM usage dramatically for multi-boxing or low-spec PCs, plus handy automation modules in one clean sidebar UI.
</p>

<p align="center">
  <a href="https://n0wayplugins.discloud.app"><img src="https://img.shields.io/badge/Hub-n0way_Plugins-6410C9?style=for-the-badge" alt="n0way Plugins Hub" /></a>
  <img src="https://img.shields.io/badge/Dalamud-API_15-FFE600?style=for-the-badge" alt="API 15" />
  <a href="https://ko-fi.com/n0way02"><img src="https://img.shields.io/badge/Support-Ko--fi-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Ko-fi" /></a>
  <a href="https://www.patreon.com/cw/n0way02"><img src="https://img.shields.io/badge/Support-Patreon-FF424D?style=for-the-badge&logo=patreon&logoColor=white" alt="Patreon" /></a>
  <a href="https://github.com/n0way02/FrenzyTweaks/issues/new"><img src="https://img.shields.io/badge/Report-Issue-24292F?style=for-the-badge&logo=github&logoColor=white" alt="Report Issue" /></a>
</p>

---

## Features

- **RAM & VRAM Optimizer (All OFF by default):**
  - **RAM Trim:** Periodic `K32EmptyWorkingSet` + DXGI GPU memory trim + live GPU VRAM telemetry.
  - **Ultra-Potato Mode:** Reversible low-VRAM `SystemConfig` preset, **Instant PS1 Smooth 3D Textures** (DX11 `PSSetSamplers` LOD hook that keeps UI/fonts/icons crisp), and **Tiny Background Window** (`360×202` in Windowed/Borderless to cut ~80–90% of render-target VRAM and restore automatically on focus).
  - **Background CPU Saver:** Lowers FPS/priority when FFXIV is unfocused.
- **Keybound Brawler Auto-Typer & Auto-Loop:** High-performance Gold Saucer Keybound Brawler auto-typer and Auto-Loop farmer.
- **Allied Societies Module:** Role-filtered Gearset selector and daily quest helper.
- **Modern Bilingual UI:** Royal-purple sidebar design with full **English & Portuguese (PT-BR)** support.

---

## Installation

1. In-game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, add:
   ```
   https://n0wayplugins.discloud.app/repo.json
   ```
3. Click **`+`** and **Save**.
4. Open `/xlplugins`, search for **FrenzyTweaks**, and install!

---

## Commands

| Command | Description |
| --- | --- |
| `/ftweaks` or `/frenzytweaks` | Open or close FrenzyTweaks |
| `/ftvram` | Toggle Ultra-Potato VRAM Saver |
| `/ftkb` | Toggle Keybound Brawler Auto-Typer |
| `/ftloop` | Toggle Keybound Brawler Auto-Loop Farm |

---

## Support & More Plugins

Part of the **[n0way Plugins](https://n0wayplugins.discloud.app)** collection. If you enjoy FrenzyTweaks, consider supporting development on **[Ko-fi](https://ko-fi.com/n0way02)** or **[Patreon](https://www.patreon.com/cw/n0way02)**!
