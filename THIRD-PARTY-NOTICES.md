# Third-party notices

Blockbustarr's own code is under the MIT License (see [LICENSE](LICENSE)). It uses or ships with the following, each under its own terms.

## Software

| Component | Where | License |
|---|---|---|
| .NET runtime and libraries (self-contained in the app) | Blockbustarr.exe | MIT, see [dotnet/runtime](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) and its [third-party notices](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT) |
| System.Security.Cryptography.ProtectedData | Blockbustarr.exe | MIT ([.NET](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT)) |
| Microsoft.Web.WebView2 SDK | Blockbustarr.exe | Microsoft WebView2 SDK license, see [nuget.org/packages/Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) |
| Microsoft Edge WebView2 Runtime | Installed separately by Windows, not shipped | [Microsoft terms](https://developer.microsoft.com/microsoft-edge/webview2/) |
| WiX Toolset v5 (+ UI and Util extensions) | Used only to build the installer | [MS-RL](https://github.com/wixtoolset/wix/blob/main/LICENSE.TXT) |

## Font

**Archivo Black**, Copyright 2017 The Archivo Black Project Authors (https://github.com/Omnibus-Type/ArchivoBlack).
Licensed under the SIL Open Font License, Version 1.1. The full license is in
[`src/Mediarr.Core/wwwroot/OFL.txt`](src/Mediarr.Core/wwwroot/OFL.txt) and ships inside the app (About › SIL Open Font License).

## Logos and trademarks

- The TMDB logo (`src/Mediarr.Core/wwwroot/tmdb-logo.svg`) is TMDB's official attribution logo, used unmodified per TMDB's
  [logo and attribution guidelines](https://www.themoviedb.org/about/logos-attribution) to identify use of the TMDB API.
  It is not covered by this project's MIT License.
- TMDB, TheTVDB, TVmaze, IMDb, Plex and Blockbuster are trademarks of their respective owners. Blockbustarr is not affiliated
  with or endorsed by any of them.

## Data

No third-party data ships with the app. Each user's copy fetches data with their own keys, under each service's terms:
[TMDB API Terms of Use](https://www.themoviedb.org/api-terms-of-use),
[TheTVDB API and data licensing](https://thetvdb.com/api-information),
[TVmaze API license (CC BY-SA 4.0)](https://www.tvmaze.com/api),
[IMDb non-commercial datasets](https://developer.imdb.com/non-commercial-datasets/) (personal, non-commercial use only).

The test suite includes TVMaze show and episode data in `tests/Mediarr.Tests/fixtures/` (see the README there), which stays under CC BY-SA 4.0.
