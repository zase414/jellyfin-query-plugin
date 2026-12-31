# Media Query for Jellyfin

Search your own REST APIs for **music**, **movies** and **TV series** from inside Jellyfin, then run
configurable actions (download, request, queue, block, …) on the results.

- A **Hledat hudbu / Find music**, **Hledat filmy / Find movies** or **Hledat seriály / Find series** button next to
  *Play All* in the header of music, movie and TV series libraries. Each library kind has its own backend; a button
  appears only once its backend has a base URL.
- A native-looking full-screen search with live results, an action menu, confirmations and notifications
- Czech and English, following each user's Jellyfin display language
- Configured in the dashboard or in a `.env` file (the file wins). API addresses and keys never reach the browser.

Requires **Jellyfin 12.4** or later.

## Installation

1. In Jellyfin, go to **Dashboard → Plugins → Repositories → +** and add:

   ```
   https://raw.githubusercontent.com/zase414/jellyfin-query-plugin/main/manifest.json
   ```

2. Go to **Dashboard → Plugins → Catalog** and install **Media Query**.
3. Restart Jellyfin, then configure it under **Dashboard → Plugins → Media Query**.

## Configuration

The simplest way is the settings page under **Dashboard → Plugins → Media Query**.

You can also use a `.env` file. Any key set there **overrides the dashboard**, and the matching field
is shown greyed out (read-only) in the GUI. Copy [`.env.example`](.env.example) (every key is commented out) to

```
<jellyfin config dir>/plugins/configurations/Jellyfin.Plugin.MediaQuery.env
```

and uncomment what you need. Every key is documented in that file. Alternatively, point `MEDIAQUERY_ENV_FILE` at
another path, or pass the variables to the Jellyfin process/container (e.g. `env_file:` in docker compose).
Changes are picked up automatically; no restart is needed.

There are three backends, `MUSIC`, `MOVIES` and `SERIES` (one per library kind), configured with the same keys:

```ini
MEDIAQUERY_MOVIES_BASE_URL=https://media.example.com/api/
MEDIAQUERY_MOVIES_HEADER_X_API_KEY=secret              # -> header "X-Api-Key: secret"

MEDIAQUERY_MOVIES_SEARCH_PATH=search?term={query}
MEDIAQUERY_MOVIES_RESULTS_PATH=data.items              # where the result array is in the JSON
MEDIAQUERY_MOVIES_FIELD_ID=imdbId                      # the id that actions receive
MEDIAQUERY_MOVIES_FIELD_TITLE={name}
MEDIAQUERY_MOVIES_FIELD_SUBTITLE={year}
MEDIAQUERY_MOVIES_FIELD_IMAGE={poster}

MEDIAQUERY_MOVIES_ACTIONS=request
MEDIAQUERY_MOVIES_ACTION_REQUEST_LABEL_EN=Request
MEDIAQUERY_MOVIES_ACTION_REQUEST_LABEL_CS=Vyžádat
MEDIAQUERY_MOVIES_ACTION_REQUEST_METHOD=POST
MEDIAQUERY_MOVIES_ACTION_REQUEST_PATH=requests
MEDIAQUERY_MOVIES_ACTION_REQUEST_BODY='{"imdb": "{id}", "title": "{name}", "user": "{user}"}'
```

- `{placeholders}` can use `{query}`, `{id}`, `{user}`, or any field of a search result by dot path
  (`{artist.name}`, `{genres[*]}`). Values are URL- or JSON-escaped automatically.
- Music searches have **Tracks / Albums tabs**: set `MEDIAQUERY_MUSIC_TAB_ALBUMS_SEARCH_PATH` (plus any other
  `MEDIAQUERY_MUSIC_TAB_ALBUMS_*` override) to enable the Albums tab. Searches wait 1 s after typing (`*_SEARCH_DELAY_MS`).
- Actions can also have an icon, a confirmation prompt, a success message, extra headers, and an admin-only flag.
- Access can be limited with `MEDIAQUERY_ADMIN_ONLY` or `MEDIAQUERY_ALLOWED_USERS`.

## Building

`./scripts/dev.sh build` builds the plugin in a container (podman or docker). Nothing gets installed
on the host. `./scripts/dev.sh up` starts a test Jellyfin with a mock API.
