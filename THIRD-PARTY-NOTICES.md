# Third-party notices

PulseLab itself is under the [MIT license](LICENSE). Packaged builds also contain:

| Component | Copyright | License |
|---|---|---|
| [B612](https://github.com/polarsys/b612) typeface | The B612 Project Authors | [SIL Open Font License 1.1](src/PulseLab.App/Assets/B612-OFL.txt), in packages as `licenses\B612-OFL.txt` |
| [.NET runtime](https://github.com/dotnet/runtime) and [WPF](https://github.com/dotnet/wpf) | .NET Foundation and contributors | [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT), with their own [third-party notices](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT) |
| [NSIS](https://nsis.sourceforge.io/) installer code, in the installer only | NSIS contributors | [zlib/libpng](https://nsis.sourceforge.io/License) |

The tests use [xUnit.net](https://github.com/xunit/xunit) (Apache 2.0) and the [.NET test SDK](https://github.com/microsoft/vstest) (MIT).
They are not part of any package.

OpenMouse is a separate project. PulseLab can link to it and read its local status, but contains none of its code.
