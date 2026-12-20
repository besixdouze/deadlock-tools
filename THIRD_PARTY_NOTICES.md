# Third-party notices

Deadlock Tools is unofficial and not affiliated with Valve. Deadlock and its assets belong to Valve Corporation.
The app reads the user's own installed game files; no game content is distributed with it.

## Libraries used as packages

| Package | Licence | Use |
| --- | --- | --- |
| ValveResourceFormat, ValveResourceFormat.Renderer | MIT | Parsing, glTF export, viewport |
| ValvePak, ValveKeyValue (VRF dependencies) | MIT | VPK and KeyValues reading |
| SharpGLTF.Core (VRF dependency) | MIT | glTF writing |
| SkiaSharp (VRF dependency) | MIT | Texture decoding |
| OpenTK | MIT | OpenGL context for the viewport |
| Avalonia, CommunityToolkit.Mvvm | MIT | Interface |
| Microsoft.Data.Sqlite, Microsoft.Extensions.Logging | MIT | Index, logging |
| SQLitePCLRaw.bundle_e_sqlite3, SQLitePCLRaw.core (Microsoft.Data.Sqlite dependencies) | Apache-2.0 | Native SQLite binding |
| SQLite (inside SQLitePCLRaw) | Public domain | Index database engine |
| NUnit, NUnit3TestAdapter, Microsoft.NET.Test.Sdk | MIT | Tests |

ValveResourceFormat: Copyright (c) ValveResourceFormat Contributors, MIT licence,
https://github.com/ValveResourceFormat/ValveResourceFormat

## Code and knowledge reused

- No source code has been copied from ValveResourceFormat. Its source (tag 21.2) was read to confirm APIs and
  behaviour, for example how the glTF exporter names animations and gives default skin weights, and how its
  Deadlock `pbr` shader reads the tint and rim masks.
- The Blender import recipe in `tools/blender/verify_package.py` and `blender/deadlock_tools_blender/importer.py` comes
  from the project brief. Blender's bundled glTF importer (io_scene_gltf2, Apache-2.0) was read to confirm how it
  names animations (63 bytes, `find_unused_name`), stashes them on NLA tracks and converts time to frames; none of
  its code is copied.

## The Blender add-on

`blender/deadlock_tools_blender` is a separate program under GPL-3.0-or-later, as Blender add-ons that use its Python
API are. Its `LICENSE` is the GPL-3.0 text as Blender ships it (`license/spdx/GPL-3.0-or-later.txt`). It uses only
Blender's Python API and Python's standard library.
- No code from FortnitePorting or RivalsPorting (GPL-3) is used.
