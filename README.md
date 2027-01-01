<p align="center">
  <img src="docs/icon.svg" width="96" alt="Blockbustarr icon">
</p>

<h1 align="center">Blockbustarr</h1>

<p align="center"><b>Be kind, rewind your library.</b><br>
A Sonarr/Radarr-style tracker for your Plex library, for Windows: missing episodes, missing collection movies, a release calendar and what's coming soon.</p>

---

Blockbustarr reads your Plex library and checks every show and movie against TheTVDB, TVMaze, TMDB and (optionally) IMDb. Then it tells you what's missing, what's airing next and what's coming soon.

> **Your data stays yours.** Blockbustarr collects absolutely no data. It has no telemetry, no analytics, no crash reports, no accounts and no developer server. Your settings, keys and library information are stored only on your own computer and never leave it.
>
> The only connections it makes are the ones it needs to do its job: to your own Plex server, and to the metadata services you set up (TMDB, TheTVDB, TVMaze, and IMDb's dataset downloads). It uses them to look up shows and movies and to load their posters. Each request carries only what that lookup needs, such as a show's title or ID and the key for that service.

It **only reads** from Plex. The one exception is your star rating: if you click the stars on a show or movie page in the Blockbustarr window, that rating is saved to Plex. It never downloads, renames or deletes media.

## Features

- **TV Shows**
  - Every show in your Plex TV libraries, with missing episodes per season, file names, resolution and size (per season, per folder and in total).
  - Anime and other shows from TheTVDB show **English episode titles** where TheTVDB has them.
  - **Specials** (season 0) are listed on each show page. They're not monitored by default, so missing specials don't count as missing; turn them on per show.
  - Tracking modes per show: *All episodes*, *Watch and delete* (only episodes newer than the last one you had count as missing), *Recent only* and *Upcoming only*.
  - **Fix match** lets you pick a different TVDB, TVMaze, TMDB or IMDb entry and episode order, and choose whether episodes match by number or by air date.
  - **This match is right** silences a "this match may be wrong" warning when you've checked the match yourself (shows and movies).
  - **No listing exists** quiets the warning for fan edits, home videos and anything else with no listing anywhere, and stops Blockbustarr looking it up (shows and movies).
  - **Covered by another episode**, for when one file holds two shows' episodes.
  - Shows whose files you delete after watching stay tracked, and come back when Plex adds them again (on the next refresh, or right away with the show's own Refresh). **Add a show** tracks a show that isn't in Plex at all.
- **Movies and Collections**
  - Your movies with resolution, HDR and file size.
  - TMDB collections show which parts you have and which are missing. Every movie, owned or missing, has its own page with release dates, its file paths (with Copy and Open folder) and a Refresh button. **Forget this movie** clears what Blockbustarr has saved for a movie (never your files or Plex) so the next full refresh reads it fresh from Plex.
- **Advanced search**: find files across your library by type (for example every `.avi`), size (tiny or huge files), files unusually small or big for their show, resolution, video codec, HDR, multiple versions or recently added. One row per file, sortable, with Copy paths and Export CSV.
- **Backups**: daily or weekly, at a time you choose, to any folder (another drive, a NAS, OneDrive). Keeps the newest copies you choose and restores in two clicks.
- **Missing**: Sonarr-style "Wanted" lists for TV and movies, with sorting, paging and **Export CSV**.
- **Calendar**: episodes and movie releases by day.
- **Coming Soon**: upcoming movies and shows you don't have yet, from TMDB. Filter by language, popularity, streaming service, network and genre, mark titles *Not interested*, or *Watch for this* to put them on your calendar. Every watched title has its own page, shows included.
- **Your Plex star ratings** on detail pages. You can change them from the Blockbustarr window.
- **Use it from any computer at home.** It has a built-in HTTPS web server with a password, so you can open it in a browser on your network.

## Requirements

- Windows 10 or 11, 64-bit.
- Microsoft Edge WebView2 Runtime. It's already part of Windows 11 and most up-to-date Windows 10 PCs; if it's missing, get the Evergreen Runtime from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/).
- A Plex Media Server that the PC can reach on your network. Blockbustarr doesn't have to run on the Plex server itself.
- The keys described below.

.NET doesn't need to be installed: the app is self-contained.

## Install

1. Download `Blockbustarr-<version>-x64.msi` from [Releases](../../releases).
2. Run it.
   - The installer adds Start menu and desktop shortcuts.
   - It adds a Windows Firewall rule for the network page (port 47823). That's why it asks for administrator rights.
   - Installing a newer version over an older one keeps all your settings. Mediarr, Blockbustarr's old name, is upgraded in place.
3. Open Blockbustarr and go to **Settings** to enter your Plex address and keys. Then click **Refresh**.

## API keys and accounts

Every user brings their own keys. Blockbustarr doesn't ship with any, and it doesn't send yours anywhere except to the service each key belongs to.

Keys can only be entered in the Blockbustarr window on the PC it runs on, never from the network page. They're stored encrypted with Windows DPAPI under your Windows account.

| Service | Needed? | What it's used for | Cost |
|---|---|---|---|
| **Plex token** | **Required** | Reading your libraries, files and ratings | Free |
| **TMDB API key** | Strongly recommended | Movies and collections, Coming Soon, TMDB matching and search, a fallback episode source | Free for personal use |
| **TheTVDB v4 API key** (+ PIN) | Optional | Episode lists in the same numbering Plex uses (aired, DVD and absolute orders) | See below |
| **TVMaze** | No key | Default episode source for TV | Free |
| **IMDb datasets** | No key | Optional per-show episode numbering ("Use IMDb numbering") | Free, personal use only |

### Plex token (required)

Blockbustarr reads your library with your Plex account's authentication token, the `X-Plex-Token`.

1. Sign in to Plex Web, open any movie or episode, and choose **Get Info › View XML**.
2. The address of the page that opens ends with `X-Plex-Token=…`. Copy that value.

See Plex's article [Finding an authentication token / X-Plex-Token](https://support.plex.tv/articles/204059436-finding-an-authentication-token-x-plex-token/). If the token isn't shown in the address, it's also stored as `PlexOnlineToken` in the Plex server's `Preferences.xml`.

Treat the token like a password: it gives full access to your Plex account. In **Settings**, also enter your server's address, for example `http://192.168.1.10:32400`.

### TMDB API key (strongly recommended)

Without TMDB there are no movie collections, no Coming Soon and no TMDB matching.

1. Create a free account at [themoviedb.org](https://www.themoviedb.org/signup).
2. Go to **Settings › API** and request a **Developer** (non-commercial) key, accepting TMDB's [API Terms of Use](https://www.themoviedb.org/api-terms-of-use).
3. Paste either the **API Key** or the **API Read Access Token** into Blockbustarr's **TMDB key** field. Both work.

### TheTVDB v4 API key and PIN (optional)

With a TVDB key, episode lists come from TheTVDB first, in the same numbering and orders Plex uses. Without one, Blockbustarr uses TVMaze, then TMDB.

TheTVDB's v4 keys are per project, and there are two kinds. See [API information](https://thetvdb.com/api-information) and their [FAQ](https://support.thetvdb.com/kb/faq.php?id=81).

- **Licensed key.** Free with attribution for projects under $50k a year in revenue. Paste it into **TVDB key** and leave **TVDB PIN** empty.
- **User-supported key.** Also needs a personal **subscriber PIN**, which comes with a [TheTVDB subscription](https://thetvdb.com/subscribe) ($11.99 a year at the time of writing). Paste the key into **TVDB key** and your PIN into **TVDB PIN**.

To create a key, sign in at thetvdb.com, open **Dashboard › Account › API Keys** and choose **Create a v4 API Key**.

### TVMaze (no key)

TVMaze's public API needs no key. It's the default episode source when there's no TVDB key.

### IMDb datasets (no key, personal use only)

If you choose **Use IMDb numbering** for a show, Blockbustarr downloads IMDb's [non-commercial datasets](https://developer.imdb.com/non-commercial-datasets/): `title.episode` and `title.basics`, a few hundred MB, at most once a week. It keeps only the episodes of the shows you set to IMDb.

IMDb allows this data only for **personal, non-commercial use**, under its [conditions of use](https://www.imdb.com/conditions). It can't be republished. Blockbustarr never uploads or shares it.

## Using it from other computers

Blockbustarr serves its pages at `https://<pc-name-or-ip>:47823` on your local network, behind a password you set in **Settings**.

- The certificate is self-signed. Browsers warn the first time, or you can install the certificate from **Settings** on each device.
- **Settings**, keys, the password, the firewall and folder access can only be changed from the Blockbustarr window on the PC it runs on.

## Your data and backups

Blockbustarr keeps its data in two folders on the PC:

- `%APPDATA%\Blockbustarr` holds settings and your encrypted keys.
- `%LOCALAPPDATA%\Blockbustarr` holds the library cache and **your choices**: monitored items, matches, tracking modes, ignored movies, the watch list and so on.

Everything except your choices can be rebuilt with a refresh. Encrypted keys only work under the same Windows account on the same PC. Turn on **Settings › Backups** to save your choices and settings to a folder of your choice on a schedule.

## Building from source

- Requirements: Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [WiX Toolset v5](https://wixtoolset.org/), which restores via NuGet.
- Layout:
  - `src/Mediarr.Core` is the web server, library logic and the web UI (`wwwroot`).
  - `src/Mediarr` is the Windows app (WPF + WebView2).
  - `tests/Mediarr.Tests` is a console test runner with fake Plex, TVMaze, TMDB, TheTVDB and IMDb servers.
  - `installer/wix` is the MSI.

  The projects keep the app's original name, Mediarr.
- Run the tests: `dotnet run --project tests/Mediarr.Tests -c Release`
- Build the app and installer on Windows: run `build-installer.cmd`.
- [BUILD.md](BUILD.md) has notes for every version.

## Credits and attribution

- **TMDB:** This product uses the TMDB API but is not endorsed or certified by TMDB.
- **TheTVDB:** Metadata provided by [TheTVDB](https://thetvdb.com).
- **TVMaze:** TV data from [TVmaze](https://www.tvmaze.com), licensed under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/).
- **IMDb:** Information courtesy of IMDb ([https://www.imdb.com](https://www.imdb.com)). Used with permission.
- **Plex:** Plex is a trademark of Plex, Inc. Blockbustarr isn't affiliated with or endorsed by Plex.
- **Font:** the banner uses [Archivo Black](https://fonts.google.com/specimen/Archivo+Black) by Omnibus-Type, under the SIL Open Font License 1.1 (see `src/Mediarr.Core/wwwroot/OFL.txt`).

Blockbustarr is a personal hobby project. It isn't affiliated with Blockbuster, Plex, TMDB, TheTVDB, TVmaze, IMDb, Sonarr or Radarr. All names and trademarks belong to their owners. Posters and artwork shown in the app come from your own Plex server or from the services above, and belong to their respective owners.

Third-party software components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## License

Blockbustarr's own code is released under the [MIT License](LICENSE). Data from the services above stays under their own terms. Each user is responsible for following the terms of the keys and accounts they use.
