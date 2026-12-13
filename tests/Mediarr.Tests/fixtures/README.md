# Test fixtures

`shows/*.json` and `index.json` contain show and episode data from [TVmaze](https://www.tvmaze.com), used to drive the test
suite's fake TVMaze server. This data is licensed by TVmaze under
[CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) and is shared here under the same license, unchanged
apart from being saved to files. It is not covered by this project's MIT License.

Poster images aren't included. The tests run without them; the fake Plex server answers "not found" for artwork.
