let activeRun = null;

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (message?.type === 'GET_IMPORT_CODES') {
    loadImportCodes()
      .then((codes) => sendResponse({ ok: true, codes }))
      .catch((error) => {
        console.error('[transcript-getter] failed to load import codes', error);
        sendResponse({ ok: false, error: error.message });
      });

    return true;
  }

  if (message?.type === 'STOP_READING') {
    if (activeRun) {
      activeRun.stopRequested = true;
      activeRun.repeatCycle = false;
      activeRun.status = 'Stopping after the current address is saved…';
    }

    sendResponse({ ok: true, active: Boolean(activeRun) });
    return true;
  }

  if (message?.type === 'GET_ADDRESS_AND_READ_TRANSCRIPT') {
    getAddressAndReadTranscript(message)
      .then((result) => sendResponse({ ok: true, ...result }))
      .catch((error) => {
        console.error('[transcript-getter] Read Transcripts failed', error);
        sendResponse({ ok: false, error: error.message });
      });

    return true;
  }

  if (message?.type === 'SET_REPEAT_CYCLE') {
    if (activeRun) {
      activeRun.repeatCycle = Boolean(message.enabled);
      activeRun.status = activeRun.repeatCycle
        ? 'Repeat cycle enabled; will continue after this batch.'
        : 'Repeat cycle disabled; will stop after this batch.';
    }

    sendResponse({ ok: true, active: Boolean(activeRun) });
    return true;
  }

  if (message?.type === 'GET_TRANSCRIPT_RUN_STATE') {
    sendResponse({ ok: true, state: getRunState() });
  }
});

async function loadImportCodes() {
  const config = await loadConfig();
  const endpointUrl = `${config.apiUrl.replace(/\/+$/, '')}/api/imports`;
  const response = await fetch(endpointUrl, {
    cache: 'no-store',
    headers: config.apiToken ? { Authorization: `Bearer ${config.apiToken}` } : {},
  });
  const imports = await response.json().catch(() => null);

  if (!response.ok) {
    throw new Error(`Could not load import codes: API responded with ${response.status}.`);
  }

  if (!Array.isArray(imports)) {
    const contentType = response.headers.get('content-type') ?? 'unknown content type';
    throw new Error(
      `The API returned ${contentType} instead of a JSON import list (HTTP ${response.status}).`
    );
  }

  return [...new Set(imports
    .map((item) => item?.code ?? item?.Code)
    .filter((code) => typeof code === 'string' && code.trim() && code !== 'ALL'))];
}

async function getAddressAndReadTranscript({ tabId, take, importCode, repeatCycle }) {
  if (!Number.isInteger(tabId)) {
    throw new Error('Could not find the active tab.');
  }

  if (activeRun) {
    throw new Error('A transcript batch is already running.');
  }

  const allowedBatchSizes = [1, 10, 20, 50, 100, 500, 1000];
  if (!allowedBatchSizes.includes(Number(take))) {
    throw new Error('Select a valid number of addresses per batch.');
  }

  if (typeof importCode !== 'string' || !importCode.trim()) {
    throw new Error('Select an import code.');
  }

  const run = {
    tabId,
    take: Number(take),
    importCode,
    repeatCycle: Boolean(repeatCycle),
    stopRequested: false,
    batches: 0,
    processed: 0,
    savedTranscripts: 0,
    savedErrorMarkers: 0,
    apiFailures: [],
    status: 'Loading descriptions…',
    currentUrl: null,
  };
  activeRun = run;

  try {
    return await processTranscriptBatches(run);
  } finally {
    activeRun = null;
  }
}

async function processTranscriptBatches(run) {
  const config = await loadConfig();
  const apiBase = config.apiUrl.replace(/\/+$/, '');
  const transcriptEndpoint = `${config.apiUrl.replace(/\/+$/, '')}/api/transcripts`;
  let stopReason = 'Repeat cycle is off.';

  while (true) {
    if (run.stopRequested) {
      stopReason = 'Stopped by user.';
      break;
    }

    run.status = 'Requesting descriptions…';
    const endpointUrl = new URL(`${apiBase}/api/descriptions/without-transcripts`);
    endpointUrl.searchParams.set('take', String(run.take));
    endpointUrl.searchParams.set('code', run.importCode);

    const response = await fetch(endpointUrl, {
      headers: config.apiToken ? { Authorization: `Bearer ${config.apiToken}` } : {},
    });
    const payload = await response.json().catch(() => null);

    if (!response.ok) {
      throw new Error(`API responded with ${response.status}: ${payload?.error ?? 'no details'}`);
    }

    const descriptions = Array.isArray(payload) ? payload : payload ? [payload] : [];
    if (descriptions.length === 0) {
      stopReason = run.stopRequested
        ? 'Stopped by user.'
        : 'No more descriptions without transcripts were found.';
      break;
    }

    run.batches++;
    for (const [index, description] of descriptions.entries()) {
      if (run.stopRequested) {
        stopReason = 'Stopped by user.';
        break;
      }

      run.status = `Processing item ${index + 1} of ${descriptions.length} in batch ${run.batches}…`;
      run.processed++;
      let videoUrl;

      try {
        if (!description?.url || typeof description.url !== 'string') {
          throw new Error('The API returned a description without a URL.');
        }

        const sourceUrl = new URL(description.url);

        if (!['http:', 'https:'].includes(sourceUrl.protocol)
          || ![
            'youtube.com',
            'www.youtube.com',
            'm.youtube.com',
            'music.youtube.com',
            'youtube-nocookie.com',
            'www.youtube-nocookie.com',
            'youtu.be',
          ].includes(sourceUrl.hostname)) {
          throw new Error('The API returned a URL that is not a YouTube address.');
        }

        if (typeof description.videoId !== 'string' || !/^[\w-]{11}$/.test(description.videoId)) {
          throw new Error('The API returned an invalid YouTube video ID.');
        }

        videoUrl = new URL(
          `https://www.youtube.com/watch?v=${encodeURIComponent(description.videoId)}`
        );
      } catch (error) {
        run.apiFailures.push(`Description ${run.processed}: ${error.message}`);
        continue;
      }

      run.currentUrl = videoUrl.href;
      let transcript;
      let extractionError;

      for (let attempt = 1; attempt <= 3; attempt++) {
        try {
          const tab = await navigateTabAndWait(run.tabId, videoUrl.href);
          await bringTabToFront(tab);
          const extraction = await sendTranscriptRequest(run.tabId);

          if (!extraction?.ok) {
            throw new Error(extraction?.error ?? 'The transcript could not be extracted.');
          }

          transcript = extraction.transcript;
          break;
        } catch (error) {
          extractionError = error;
          console.warn(
            `[transcript-getter] transcript attempt ${attempt}/3 failed for ${videoUrl.href}`,
            error
          );

          if (attempt < 3) {
            await sleep(2000);
          }
        }
      }

      const request = transcript
        ? {
            url: transcript.url,
            videoId: transcript.videoId,
            language: transcript.language,
            isAutoGenerated: transcript.isAutoGenerated,
            text: transcript.text,
            segments: transcript.segments,
          }
        : {
            url: videoUrl.href,
            videoId: description.videoId,
            text: `ERROR:::${extractionError?.message ?? 'Transcript could not be extracted.'}`,
            segments: [],
          };

      console.log('[transcript-getter] request', {
        apiUrl: transcriptEndpoint,
        body: request,
      });

      try {
        const saveResponse = await fetch(transcriptEndpoint, {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            ...(config.apiToken ? { Authorization: `Bearer ${config.apiToken}` } : {}),
          },
          body: JSON.stringify(request),
        });
        const savePayload = await saveResponse.json().catch(() => null);
        console.log('[transcript-getter] response', saveResponse.status, savePayload);

        if (!saveResponse.ok) {
          throw new Error(
            `API responded with ${saveResponse.status}: ${savePayload?.error ?? 'no details'}`
          );
        }

        if (transcript) {
          run.savedTranscripts++;
        } else {
          run.savedErrorMarkers++;
        }
      } catch (error) {
        console.error('[transcript-getter] failed to save description', videoUrl.href, error);
        run.apiFailures.push(`${videoUrl.href}: ${error.message}`);
      } finally {
        await sleep(1000 + Math.floor(Math.random() * 2001));
      }

      if (run.stopRequested) {
        stopReason = 'Stopped by user.';
        break;
      }
    }

    if (run.stopRequested) {
      stopReason = 'Stopped by user.';
      break;
    }

    if (!run.repeatCycle) {
      stopReason = 'Repeat cycle is off.';
      break;
    }
  }

  return {
    ...getRunState(run),
    active: false,
    stopReason,
  };
}

function getRunState(run = activeRun) {
  if (!run) {
    return { active: false };
  }

  return {
    active: true,
    take: run.take,
    importCode: run.importCode,
    repeatCycle: run.repeatCycle,
    stopRequested: run.stopRequested,
    batches: run.batches,
    processed: run.processed,
    savedTranscripts: run.savedTranscripts,
    savedErrorMarkers: run.savedErrorMarkers,
    apiFailures: [...run.apiFailures],
    status: run.status,
    currentUrl: run.currentUrl,
  };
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

function navigateTabAndWait(tabId, url) {
  return new Promise((resolve, reject) => {
    let navigationStarted = false;
    const timeout = setTimeout(
      () => finish(new Error('The YouTube page did not finish loading.')),
      30000
    );

    function finish(error, tab) {
      clearTimeout(timeout);
      chrome.tabs.onUpdated.removeListener(onUpdated);

      if (error) {
        reject(error);
      } else {
        resolve(tab);
      }
    }

    function onUpdated(updatedTabId, changeInfo, tab) {
      if (updatedTabId !== tabId) {
        return;
      }

      if (changeInfo.status === 'loading') {
        navigationStarted = true;
      } else if (changeInfo.status === 'complete' && navigationStarted) {
        finish(null, tab);
      }
    }

    chrome.tabs.onUpdated.addListener(onUpdated);
    chrome.tabs.update(tabId, { url })
      .then((tab) => {
        if (tab.status === 'complete' && tab.url === url) {
          finish(null, tab);
        }
      })
      .catch((error) => finish(error));
  });
}

async function bringTabToFront(tab) {
  try {
    await chrome.tabs.update(tab.id, { active: true });
    await chrome.windows.update(tab.windowId, { focused: true });
  } catch (error) {
    console.warn('[transcript-getter] could not focus the tab window', error);
  }
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function sendTranscriptRequest(tabId) {
  const deadline = Date.now() + 10000;
  let lastError;

  while (Date.now() < deadline) {
    try {
      return await chrome.tabs.sendMessage(tabId, { type: 'READ_TRANSCRIPT' });
    } catch (error) {
      lastError = error;
      await new Promise((resolve) => setTimeout(resolve, 250));
    }
  }

  throw new Error(`The page helper is not loaded: ${lastError?.message ?? 'unknown error'}`);
}
