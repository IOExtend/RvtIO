# Third-party notices

RvtIO uses the following components.

| Component | Use | License |
|---|---|---|
| [BouncyCastle.Cryptography](https://github.com/bcgit/bc-csharp) 2.7.0 | streaming SHA-256 in browser builds | MIT-based (see license below) |
| [OpenMcdf](https://github.com/ironfede/openmcdf) 3.4.0 | reads the compound file container of Revit files | MPL-2.0 |
| [SharpZipLib](https://github.com/icsharpcode/SharpZipLib) 1.4.2 | stream decompression | MIT |
| [IOScene](https://github.com/IOExtend/IOScene) | scene contract used by RvtIO.Scene and RvtIO.Nwc | MIT, copyright (c) 2026 mahach666 |
| [NwcIO](https://github.com/IOExtend/NwcIO) 0.18.0 | NWC writer bundled with RvtIO.Nwc | MIT, copyright (c) 2026 mahach666 |
| .NET runtime libraries (DeflateManaged sources, `src/RvtIO/DeflateManaged`) | managed inflate implementation adapted for tolerant decoding | MIT, copyright (c) .NET Foundation and Contributors |

Development and build-time packages (xunit, Microsoft.NET.Test.Sdk, Microsoft.SourceLink.GitHub) are not part of the
published packages.

Autodesk and Revit are trademarks of Autodesk, Inc. RvtIO is not affiliated with, endorsed by or sponsored by Autodesk.

## Bouncy Castle license

From the BouncyCastle.Cryptography 2.7.0 NuGet package, `LICENSE.md`
([upstream release](https://github.com/bcgit/bc-csharp/blob/release-2.7.0/LICENSE.md)).

MIT License (https://opensource.org/licenses/MIT)

Copyright (c) 2000-2026 The Legion of the Bouncy Castle Inc. (https://www.bouncycastle.org).
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sub license, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions: The above copyright notice and this
permission notice shall be included in all copies or substantial portions of the Software.

**THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT
OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.**
