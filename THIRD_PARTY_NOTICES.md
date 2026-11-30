# Third-party notices

Portable Dusk builds include third-party software. Those components remain subject to their own licenses; Dusk's MIT license does not replace them.

## Direct runtime dependencies

| Package | Version | License | Upstream |
| --- | --- | --- | --- |
| CommunityToolkit.WinUI.Controls.SettingsControls | 8.2.251219 | MIT. Copyright © .NET Foundation and Contributors. All rights reserved. | https://github.com/CommunityToolkit/Windows |
| Microsoft.WindowsAppSDK | 1.8.260921001 | Microsoft Software License Terms | https://github.com/microsoft/windowsappsdk |

License texts:

- [Windows Community Toolkit MIT License](https://github.com/CommunityToolkit/Windows/blob/main/License.md)
- [Windows App SDK repository and license information](https://github.com/microsoft/windowsappsdk)

`Microsoft.Windows.SDK.BuildTools` and `Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer` are build-time dependencies and are not runtime components of the portable application.

## Transitive dependencies

The build also restores transitive NuGet dependencies. They are used without modification and retain the license metadata and notices provided by their respective packages. To inspect the resolved dependency graph:

```powershell
dotnet list Dusk.slnx package --include-transitive
```
