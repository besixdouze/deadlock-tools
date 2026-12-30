# Third-party notices

Deadlock Tools is unofficial and not affiliated with Valve. Deadlock and its assets belong to Valve Corporation.
The app reads the user's own installed game files; no game content is distributed with it.

Deadlock Tools is MIT licensed (`LICENSE`); the Blender add-on is GPL-3.0-or-later (see below). The Unreal Engine
plugin (`unreal/DeadlockTools`) is MIT too: it holds no code from Epic Games and calls the engine's Python interface
in the user's own Unreal Engine. Unreal Engine belongs to Epic Games, Inc.; this project is not affiliated with it.

## Libraries used as packages

| Package | Licence | Use |
| --- | --- | --- |
| ValveResourceFormat, ValveResourceFormat.Renderer | MIT | Parsing, glTF export, viewport |
| ValvePak, ValveKeyValue (VRF dependencies) | MIT | VPK and KeyValues reading |
| SharpGLTF.Core (VRF dependency) | MIT | glTF writing |
| SkiaSharp (VRF dependency) | MIT | Texture decoding |
| OpenTK | MIT | OpenGL context for the viewport |
| GLFW (native, inside OpenTK.redist.glfw) | zlib | Window and OpenGL context creation |
| Avalonia, Avalonia.Themes.Fluent, CommunityToolkit.Mvvm | MIT | Interface |
| MicroCom.Runtime, Tmds.DBus.Protocol (Avalonia dependencies) | MIT | Interface plumbing |
| HarfBuzzSharp (Avalonia dependency); HarfBuzz itself, native inside it | MIT; Old MIT | Text shaping |
| Skia (native, inside SkiaSharp) | BSD-3-Clause | 2D drawing |
| ANGLE (native, in Avalonia.Angle.Windows.Natives), Copyright The ANGLE Project Authors | BSD-3-Clause | OpenGL ES on Direct3D for the interface |
| Velopack | MIT | Installer and updates |
| Datamodel.NET (KeyValues2), TinyBCSharp, NLayer, K4os.Compression.LZ4 (VRF dependencies) | MIT | DMX, BCn textures, MP3 (also used directly, to play and convert voice lines), LZ4 |
| Blake3 (Blake3.NET, VRF dependency) | BSD-2-Clause | Hashing |
| Vortice.SPIRV, Vortice.SpirvCross (renderer dependencies) | MIT | Shader translation |
| SPIRV-Cross (native, inside Vortice.SpirvCross) | Apache-2.0 | Shader translation |
| .NET runtime (the installer is self-contained) | MIT | Runs the app |
| Jost typeface by the Jost Project Authors (github.com/indestructible-type/Jost, commit 35f141c; Book, Medium, Semi, Bold), in `src/DeadlockTools.App/Assets/Fonts/Jost` with its `OFL.txt` | SIL Open Font License 1.1 | Interface text until the game's fonts load, and for glyphs they lack |
| Microsoft.Data.Sqlite, Microsoft.Extensions.Logging | MIT | Index, logging |
| SQLitePCLRaw.bundle_e_sqlite3, SQLitePCLRaw.core (Microsoft.Data.Sqlite dependencies) | Apache-2.0 | Native SQLite binding |
| SQLite (inside SQLitePCLRaw) | Public domain | Index database engine |
| NUnit, NUnit3TestAdapter, Microsoft.NET.Test.Sdk | MIT | Tests |

ValveResourceFormat: Copyright (c) ValveResourceFormat Contributors, MIT licence,
https://github.com/ValveResourceFormat/ValveResourceFormat

The map export (`src/DeadlockTools.Source2/Maps`) follows ValveResourceFormat's world exporter and the Deadlock shaders of
its renderer (`Renderer/Shaders/citadel`) for how a map's objects are placed and how each material's textures combine.

## Bundled assets

- `src/DeadlockTools.Viewport/Resources/industrial_sunset_puresky.vtex_c`: Poly Haven "Industrial Sunset (Pure Sky)"
  HDRI by Sergej Majboroda and Jarod Guest, CC0-1.0, https://polyhaven.com/a/industrial_sunset_puresky. The compiled
  file is the one ValveResourceFormat ships in `GUI/Utils` for its viewer's default lighting; it is not a game file.

- The interface icons (`src/DeadlockTools.App/Theme/Icons.axaml`) were drawn for this project. No icon set is used.
  The three logos in that file are the exception; see the next section.

## Logos of other programs

The app shows three marks, in one colour, where it sends a hero to that program (the Plugins page and the send
buttons). They say which program a button talks to and nothing more: Deadlock Tools is not made, endorsed or
sponsored by the Blender Foundation, Epic Games or Unity Technologies. The marks belong to their owners, are trademarks, and are
**not** covered by this project's MIT licence. Each owner has its own rules for its logo; read them before changing
how the marks are shown, and remove a mark if its owner asks.

- **Blender**: `LogoBlender` is the path of `release/freedesktop/icons/symbolic/apps/blender-symbolic.svg` from
  Blender's source (https://projects.blender.org/blender/blender, mirrored at https://github.com/blender/blender),
  the one-colour icon Blender ships for desktops. The Blender logo is a trademark of the Blender Foundation; its
  rules are at https://www.blender.org/about/logo/.
- **Unreal Engine**: `LogoUnreal` is the path of `Engine/Content/Slate/Starship/Common/unreal-circle-thick.svg` from
  an Unreal Engine 5.8 install, the one-colour mark the editor shows. Unreal, Unreal Engine and the Unreal Engine
  logo are trademarks or registered trademarks of Epic Games, Inc. in the United States and elsewhere; its rules
  are at https://www.unrealengine.com/branding.

- **Unity**: `LogoUnity` is the path of `icons/unity.svg` from Simple Icons
  (https://github.com/simple-icons/simple-icons), whose drawings are published under CC0 1.0. That covers the
  drawing, not the mark: Unity and the Unity logo are trademarks or registered trademarks of Unity Technologies or
  its affiliates in the U.S. and elsewhere; its rules are at https://unity.com/legal/branding-trademarks.

The shapes are unchanged: the path data was only rewritten with absolute coordinates, and the Unreal mark's circle, a
stroke in the file, is the same ring as a filled shape.

## Game content read at run time, never shipped

Deadlock's fonts (VALVEPulp, VALVEOracle in `game/citadel/panorama/fonts/`) and hero art (portrait cards,
backgrounds, hand-lettered names) belong to Valve. The app reads them from the user's own install while it runs,
read-only, and keeps decoded copies only in the user's local cache folder. They are not in this repository, the
installer or any release.

## Code and knowledge reused

- No source code has been copied from ValveResourceFormat. Its source (tag 21.2) was read to confirm APIs and
  behaviour, for example how the glTF exporter names animations and gives default skin weights, and how its
  Deadlock `pbr` shader reads the tint and rim masks.
- The viewport (`DeadlockTools.Viewport`) drives VRF's renderer in the order VRF's own viewer does
  (`GLSceneViewer`, `GLBaseControl`, `RenderLoopThread`, read at tag 21.2): renderer set-up, default lighting from
  the bundled sky, the tools pass for the grid, one render thread per OpenGL context. The code is written here, not
  copied.
- The Blender import recipe in `tools/blender/verify_package.py` and `blender/deadlock_tools_blender/importer.py` comes
  from the project brief. Blender's bundled glTF importer (io_scene_gltf2, Apache-2.0) was read to confirm how it
  names animations (63 bytes, `find_unused_name`), stashes them on NLA tracks and converts time to frames; none of
  its code is copied.

## The Blender add-on

`blender/deadlock_tools_blender` is a separate program under GPL-3.0-or-later, as Blender add-ons that use its Python
API are. Its `LICENSE` is the GPL-3.0 text as Blender ships it (`license/spdx/GPL-3.0-or-later.txt`). It uses only
Blender's Python API and Python's standard library.
- No code from FortnitePorting or RivalsPorting (GPL-3) is used.
