# Media Query for Jellyfin

Search your own REST APIs for **music** and for **movies/shows** from inside Jellyfin, then run
configurable actions (download, request, queue, block, …) on the results.

- A **Hledat hudbu / Find music** or **Hledat média / Find media** button next to *Play All* in the library header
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
is locked in the GUI. Copy [`.env.example`](.env.example) (every key is commented out) to

```
<jellyfin config dir>/plugins/configurations/Jellyfin.Plugin.MediaQuery.env
```

and uncomment what you need. Every key is documented in that file. Alternatively, point `MEDIAQUERY_ENV_FILE` at
another path, or pass the variables to the Jellyfin process/container (e.g. `env_file:` in docker compose).
Changes are picked up automatically; no restart is needed.

There are two backends, `MUSIC` and `MEDIA`, configured with the same keys:

```ini
MEDIAQUERY_MEDIA_BASE_URL=https://media.example.com/api/
MEDIAQUERY_MEDIA_HEADER_X_API_KEY=secret              # -> header "X-Api-Key: secret"

MEDIAQUERY_MEDIA_SEARCH_PATH=search?term={query}
MEDIAQUERY_MEDIA_RESULTS_PATH=data.items              # where the result array is in the JSON
MEDIAQUERY_MEDIA_FIELD_ID=imdbId                      # the id that actions receive
MEDIAQUERY_MEDIA_FIELD_TITLE={name}
MEDIAQUERY_MEDIA_FIELD_SUBTITLE={year}
MEDIAQUERY_MEDIA_FIELD_IMAGE={poster}

MEDIAQUERY_MEDIA_ACTIONS=request
MEDIAQUERY_MEDIA_ACTION_REQUEST_LABEL_EN=Request
MEDIAQUERY_MEDIA_ACTION_REQUEST_LABEL_CS=Vyžádat
MEDIAQUERY_MEDIA_ACTION_REQUEST_METHOD=POST
MEDIAQUERY_MEDIA_ACTION_REQUEST_PATH=requests
MEDIAQUERY_MEDIA_ACTION_REQUEST_BODY='{"imdb": "{id}", "title": "{name}", "user": "{user}"}'
```

- `{placeholders}` can use `{query}`, `{id}`, `{user}`, or any field of a search result by dot path
  (`{artist.name}`, `{genres[*]}`). Values are URL- or JSON-escaped automatically.
- Actions can also have an icon, a confirmation prompt, a success message, extra headers, and an admin-only flag.
- Access can be limited with `MEDIAQUERY_ADMIN_ONLY` or `MEDIAQUERY_ALLOWED_USERS`.

## Building

`./scripts/dev.sh build` builds the plugin in a container (podman or docker). Nothing gets installed
on the host. `./scripts/dev.sh up` starts a test Jellyfin with a mock API.
