# YouTube Transcript Getter

Chrome extension that reads the transcript of the current YouTube video and posts it to the
BookmarksReader API.

## Install

1. Start the API (`BookmarksReader.API`), for example:
   ```powershell
   $env:BOOKMARKS_API_TOKEN = "your-token"
   $env:ASPNETCORE_URLS = "http://127.0.0.1:5099"
   dotnet run --project src\BookmarksReader\BookmarksReader.API
   ```
2. Open `chrome://extensions`, enable **Developer mode**, click **Load unpacked** and select this
   folder (`src\YoutubeTranscriptGetter`).
3. Edit `config.json` in this folder:
   ```json
   {
     "apiUrl": "http://127.0.0.1:5099",
     "apiToken": "your-token"
   }
   ```
   After changing the file, press the reload button for the extension on `chrome://extensions`.
4. Click the extension icon. The **API base URL** field shows the address taken from `config.json`.
   Enter another address to use a different API host and press **Check**: the address is validated,
   saved in `chrome.storage.local` (it overrides `apiUrl` from `config.json`) and checked against
   `/api/imports`. A saved address is used by both the popup and the background worker.
5. Choose a batch size and import code, then press **Read Transcripts** to
   process descriptions without transcripts. Enable **Repeat in Cycle** to keep requesting batches
   until there are no more matches; turn it off to stop after the current batch.

## How it works

- `content.js` runs on `youtube.com/watch` pages. It clicks the video's **Show transcript**
  control (expanding the description or the “more” menu if needed), waits until transcript
  segments are visible and reads them with their timestamps. Both YouTube layouts are supported:
  the legacy `ytd-transcript-renderer` panel and the current “In this video / Transcript” panel
  that renders `transcript-segment-view-model` items and has no `ytd-transcript-renderer`.
- `popup.js` sends the extracted transcript to the API with a `Bearer` token, logs the request and
  the response to the extension console, and shows the result. `background.js` runs the
  **Read Transcripts** workflow in the current tab, supports batches of 1–1000 addresses filtered by
  import code, retries transcript extraction up to three times, and submits an `ERROR:::` marker if
  extraction still fails.
- `config.json` holds the default API endpoint and token; the token is read every time you press
  the button. The base URL can be overridden in the popup and is stored in `chrome.storage.local`.

## Console logs

Right-click the extension popup and choose **Inspect** to see `[transcript-getter] request` and
`[transcript-getter] response` entries.

## Limitations

- The video must have captions (manual or auto-generated); otherwise the panel is absent.
- The extension follows YouTube's UI, so a redesign or an unusual locale can break the selectors.
  Russian and English button labels are recognised.
- The API endpoint must be reachable from the browser; `http://127.0.0.1` works for a locally
  running API. The extension requests host access for `http://*/*` and `https://*/*` so a remote
  API address can be used without editing the manifest.
