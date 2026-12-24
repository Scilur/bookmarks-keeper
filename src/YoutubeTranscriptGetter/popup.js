const button = document.getElementById('read');
const getAddressButton = document.getElementById('get-address');
const stopReadingButton = document.getElementById('stop-reading');
const statusElement = document.getElementById('status');
const takeSelect = document.getElementById('take');
const importCodeSelect = document.getElementById('import-code');
const repeatCycleToggle = document.getElementById('repeat-cycle');
const apiUrlInput = document.getElementById('api-url');
const checkApiButton = document.getElementById('check-api');
const apiStatusElement = document.getElementById('api-status');
let importCodesLoaded = false;
let runActive = false;
let readInProgress = false;
let currentTabSupported = false;
let stateRequestPending = false;
let repeatCycleUpdatePending = false;

apiUrlInput.addEventListener('change', async () => {
  try {
    await saveApiUrlFromInput(true);
  } catch (error) {
    console.error('[transcript-getter] failed to save API base URL', error);
    setApiStatus(`Could not save the API base URL: ${error.message}`, true);
  }
});

checkApiButton.addEventListener('click', async () => {
  await checkApiAddress();
});

getAddressButton.addEventListener('click', async () => {
  getAddressButton.disabled = true;
  button.disabled = true;
  takeSelect.disabled = true;
  importCodeSelect.disabled = true;
  setStatus('Starting transcript processing…');

  try {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });

    if (!tab?.id) {
      throw new Error('Could not find the active tab.');
    }

    const result = await chrome.runtime.sendMessage({
      type: 'GET_ADDRESS_AND_READ_TRANSCRIPT',
      tabId: tab.id,
      take: Number(takeSelect.value),
      importCode: importCodeSelect.value,
      repeatCycle: repeatCycleToggle.checked,
    });

    if (!result?.ok) {
      throw new Error(result?.error ?? 'The transcript could not be read.');
    }

    const summary = result.processed === 0
      ? 'No descriptions without transcripts were found.'
      : `Processed ${result.processed} addresses in ${result.batches} batches. ` +
        `Transcripts saved: ${result.savedTranscripts}; error markers saved: ${result.savedErrorMarkers}.`;
    const failures = result.apiFailures?.length
      ? ` API failures: ${result.apiFailures.join(' | ')}`
      : '';
    setStatus(`${summary} ${result.stopReason ?? ''}${failures}`, result.apiFailures?.length > 0);
  } catch (error) {
    console.error('[transcript-getter] failed', error);
    setStatus(`Error: ${error.message}`, true);
  } finally {
    repeatCycleToggle.checked = false;
    await refreshRunState();
  }
});

stopReadingButton.addEventListener('click', async () => {
  stopReadingButton.disabled = true;
  setStatus('Stopping after the current address is saved…');

  try {
    const result = await chrome.runtime.sendMessage({ type: 'STOP_READING' });

    if (!result?.ok) {
      throw new Error(
        result?.error ??
        'Could not stop transcript processing: the background service did not respond to STOP_READING. ' +
        'Reload the extension on chrome://extensions.'
      );
    }

    await refreshRunState();
  } catch (error) {
    console.error('[transcript-getter] failed to stop processing', error);
    setStatus(`Error: ${error.message}`, true);
    stopReadingButton.disabled = false;
  }
});

repeatCycleToggle.addEventListener('change', async () => {
  repeatCycleUpdatePending = true;
  setStatus(
    repeatCycleToggle.checked
      ? 'Repeat in Cycle enabled.'
      : 'Repeat in Cycle disabled.'
  );

  try {
    const result = await chrome.runtime.sendMessage({
      type: 'SET_REPEAT_CYCLE',
      enabled: repeatCycleToggle.checked,
    });

    if (result && !result.ok) {
      throw new Error(result?.error ?? 'Could not update Repeat in Cycle.');
    }
  } catch (error) {
    console.error('[transcript-getter] failed to update repeat cycle', error);
    setStatus(`Error: ${error.message}`, true);
  } finally {
    repeatCycleUpdatePending = false;
  }
});

button.addEventListener('click', async () => {
  readInProgress = true;
  button.disabled = true;
  getAddressButton.disabled = true;
  setStatus('Reading the transcript…');

  try {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });

    if (!tab?.id || !isSupportedTranscriptPage(tab.url)) {
      throw new Error('Open a YouTube video page first.');
    }

    let extraction;
    try {
      extraction = await chrome.tabs.sendMessage(tab.id, { type: 'READ_TRANSCRIPT' });
    } catch {
      throw new Error('The page helper is not loaded. Reload the YouTube tab and try again.');
    }

    if (!extraction?.ok) {
      throw new Error(extraction?.error ?? 'The transcript could not be extracted.');
    }

    const transcript = extraction.transcript;
    const config = await loadConfig();

    const request = {
      url: transcript.url,
      videoId: transcript.videoId,
      language: transcript.language,
      isAutoGenerated: transcript.isAutoGenerated,
      text: transcript.text,
      segments: transcript.segments,
    };

    const endpointUrl = config.apiUrl + '/api/transcripts';

    console.log('[transcript-getter] request', {
      apiUrl: endpointUrl,
      body: request,
    });

    const response = await fetch(endpointUrl, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        ...(config.apiToken ? { Authorization: `Bearer ${config.apiToken}` } : {}),
      },
      body: JSON.stringify(request),
    });

    const payload = await response.json().catch(() => null);
    console.log('[transcript-getter] response', response.status, payload);

    if (!response.ok) {
      throw new Error(`API responded with ${response.status}: ${payload?.error ?? 'no details'}`);
    }

    setStatus(
      `Saved (${payload?.status ?? 'ok'}). Characters: ${transcript.text.length}. ` +
      `Segments: ${transcript.segments.length}. Matched bookmarks: ${payload?.matchedBookmarks ?? 0}.`
    );
  } catch (error) {
    console.error('[transcript-getter] failed', error);
    setStatus(`Error: ${error.message}`, true);
  } finally {
    readInProgress = false;
    await refreshRunState();
  }
});

initializeApiAddress();
initializeControls();
refreshCurrentTabSupport();
refreshRunState();
setInterval(refreshRunState, 750);
chrome.tabs.onActivated.addListener(refreshCurrentTabSupport);
chrome.tabs.onUpdated.addListener((_tabId, changeInfo, tab) => {
  if (tab.active && (changeInfo.url || changeInfo.status === 'complete')) {
    refreshCurrentTabSupport();
  }
});

async function initializeControls() {
  try {
    const response = await chrome.runtime.sendMessage({ type: 'GET_IMPORT_CODES' });

    if (!response) {
      throw new Error(
        'The extension background did not respond. Reload the extension on chrome://extensions.'
      );
    }

    if (!response.ok) {
      throw new Error(response.error ?? 'The extension background could not load import codes.');
    }

    if (!Array.isArray(response.codes)) {
      throw new Error('The extension background returned an invalid import-code list.');
    }

    importCodeSelect.replaceChildren();
    addImportOption('ALL');

    for (const code of response.codes) {
      addImportOption(code);
    }

    importCodesLoaded = true;
    await refreshRunState();
  } catch (error) {
    console.error('[transcript-getter] failed to load import codes', error);
    setStatus(`Could not load import codes: ${error.message}`, true);
  }
}

function addImportOption(code) {
  const option = document.createElement('option');
  option.value = code;
  option.textContent = code;
  importCodeSelect.append(option);
}

async function refreshCurrentTabSupport() {
  try {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    currentTabSupported = isSupportedTranscriptPage(tab?.url);
    await refreshRunState();
  } catch (error) {
    currentTabSupported = false;
    console.error('[transcript-getter] failed to check active page', error);
    await refreshRunState();
  }
}

function isSupportedTranscriptPage(url) {
  if (!url) {
    return false;
  }

  try {
    const page = new URL(url);
    const videoId = page.searchParams.get('v');

    return page.protocol === 'https:'
      && page.hostname === 'www.youtube.com'
      && page.pathname === '/watch'
      && Boolean(videoId);
  } catch {
    return false;
  }
}

async function refreshRunState() {
  if (stateRequestPending) {
    return;
  }

  stateRequestPending = true;

  try {
    const response = await chrome.runtime.sendMessage({ type: 'GET_TRANSCRIPT_RUN_STATE' });

    if (!response?.ok) {
      throw new Error(response?.error ?? 'Could not read transcript processing status.');
    }

    const state = response.state;
    runActive = Boolean(state?.active);
    stopReadingButton.hidden = !runActive;
    stopReadingButton.disabled = Boolean(state?.stopRequested);
    const controlsLocked = runActive || readInProgress;
    getAddressButton.disabled = controlsLocked || !importCodesLoaded;
    button.disabled = controlsLocked || !currentTabSupported;
    takeSelect.disabled = controlsLocked;
    importCodeSelect.disabled = controlsLocked || !importCodesLoaded;

    if (runActive) {
      takeSelect.value = String(state.take);
      importCodeSelect.value = state.importCode;
      if (!repeatCycleUpdatePending) {
        repeatCycleToggle.checked = state.repeatCycle;
      }
      const currentUrl = state.currentUrl ? ` ${state.currentUrl}` : '';
      setStatus(
        `${state.status} Processed: ${state.processed}; saved: ${state.savedTranscripts}; ` +
        `error markers: ${state.savedErrorMarkers}.${currentUrl}`
      );
    }
  } catch (error) {
    console.error('[transcript-getter] failed to read processing status', error);
  } finally {
    stateRequestPending = false;
  }
}

async function loadConfig() {
  const response = await fetch(chrome.runtime.getURL('config.json'), { cache: 'no-store' });

  if (!response.ok) {
    throw new Error('config.json is missing or unreadable.');
  }

  const config = await response.json();
  let storedApiUrl = '';

  try {
    const stored = await chrome.storage.local.get({ apiUrl: '' });
    storedApiUrl = stored.apiUrl || '';
  } catch (error) {
    console.warn('[transcript-getter] could not read the saved API base URL', error);
  }

  const apiUrl = normalizeApiUrl(storedApiUrl) || normalizeApiUrl(config.apiUrl);

  if (!apiUrl) {
    throw new Error(
      'API base URL is not configured: enter it in the popup or set "apiUrl" in config.json.'
    );
  }

  config.apiUrl = apiUrl;

  console.log('[transcript-getter] config', { apiUrl: config.apiUrl });

  return config;
}

function normalizeApiUrl(value) {
  if (typeof value !== 'string' || !value.trim()) {
    return null;
  }

  try {
    const url = new URL(value.trim());

    if (!['http:', 'https:'].includes(url.protocol)
      || !url.hostname
      || url.username
      || url.password
      || url.search
      || url.hash) {
      return null;
    }

    return `${url.origin}${url.pathname.replace(/\/+$/, '')}`;
  } catch (error) {
    return null;
  }
}

function buildAuthHeaders(config, extra = {}) {
  return {
    ...extra,
    ...(config.apiToken ? { Authorization: `Bearer ${config.apiToken}` } : {}),
  };
}

async function initializeApiAddress() {
  try {
    const config = await loadConfig();
    apiUrlInput.value = config.apiUrl;
  } catch (error) {
    console.error('[transcript-getter] failed to load API base URL', error);
    setApiStatus(error.message, true);
  }
}

async function saveApiUrlFromInput(showSaved) {
  const normalized = normalizeApiUrl(apiUrlInput.value);

  if (!normalized) {
    setApiStatus(
      'Enter a valid http(s) API base URL, for example http://127.0.0.1:5099.',
      true
    );
    return null;
  }

  apiUrlInput.value = normalized;
  await chrome.storage.local.set({ apiUrl: normalized });

  if (showSaved) {
    setApiStatus(`Saved API base URL: ${normalized}`);
  }

  return normalized;
}

async function checkApiAddress() {
  checkApiButton.disabled = true;

  try {
    const normalized = await saveApiUrlFromInput(false);

    if (!normalized) {
      return;
    }

    setApiStatus('Checking API…');
    const config = await loadConfig();
    const endpoint = `${config.apiUrl}/api/imports`;
    let response;

    try {
      response = await fetch(endpoint, {
        cache: 'no-store',
        headers: buildAuthHeaders(config),
      });
    } catch (error) {
      throw new Error(`API is not reachable at ${config.apiUrl}: ${error.message}`);
    }

    const payload = await response.json().catch(() => null);

    if (!response.ok) {
      const details = payload?.error ?? payload?.title ?? `HTTP ${response.status}`;
      throw new Error(`API check failed (${response.status}): ${details}`);
    }

    if (!Array.isArray(payload)) {
      throw new Error(`Unexpected response from ${endpoint}: expected a JSON import list.`);
    }

    const codes = [...new Set(payload
      .map((item) => item?.code ?? item?.Code)
      .filter((code) => typeof code === 'string' && code.trim() && code !== 'ALL'))];
    setApiStatus(
      `API check passed: ${codes.length} import code(s) available at ${config.apiUrl}.`,
      false,
      true
    );

    await initializeControls();
  } catch (error) {
    console.error('[transcript-getter] API check failed', error);
    setApiStatus(error.message, true);
  } finally {
    checkApiButton.disabled = false;
  }
}

function setApiStatus(text, isError = false, isSuccess = false) {
  apiStatusElement.textContent = text;
  apiStatusElement.classList.toggle('error', isError);
  apiStatusElement.classList.toggle('success', isSuccess);
}

function setStatus(text, isError = false) {
  statusElement.textContent = text;
  statusElement.classList.toggle('error', isError);
}
