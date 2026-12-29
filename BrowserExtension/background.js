const BRIDGE_URL = "http://127.0.0.1:47892";
const MAX_ITEMS_PER_TAB = 20;
const MIN_DIRECT_MEDIA_BYTES = 250 * 1024;

// Notify desktop app that the extension is installed & active
function sendExtensionHeartbeat() {
  fetch(`${BRIDGE_URL}/ping?source=ext`).catch(() => {});
}
chrome.runtime.onInstalled.addListener(sendExtensionHeartbeat);
chrome.runtime.onStartup.addListener(sendExtensionHeartbeat);
chrome.alarms.create("hoangidm_heartbeat", { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === "hoangidm_heartbeat") sendExtensionHeartbeat();
});
chrome.tabs.onActivated.addListener(sendExtensionHeartbeat);
setInterval(sendExtensionHeartbeat, 15000);
sendExtensionHeartbeat();

const mediaByTab = new Map();
const metaByTab = new Map();

function getTabList(tabId) {
  if (!mediaByTab.has(tabId)) mediaByTab.set(tabId, []);
  return mediaByTab.get(tabId);
}

function getTabMeta(tabId) {
  if (!metaByTab.has(tabId)) {
    metaByTab.set(tabId, { thumbnail: "", duration: 0, resolution: "", title: "" });
  }
  return metaByTab.get(tabId);
}

function updateBadge(tabId) {
  const list = mediaByTab.get(tabId) || [];
  const count = list.length;
  chrome.action.setBadgeText({ tabId, text: count > 0 ? String(count) : "" });
  chrome.action.setBadgeBackgroundColor({ tabId, color: "#0284C7" });
}

function getCleanPath(urlStr) {
  try {
    return new URL(urlStr).pathname.toLowerCase();
  } catch {
    return "";
  }
}

function normalizeMediaUrl(urlStr) {
  try {
    const u = new URL(urlStr);
    // Facebook/Instagram DASH players request byte ranges via query params; strip them to get the full file
    if (u.searchParams.has("bytestart") || u.searchParams.has("byteend")) {
      u.searchParams.delete("bytestart");
      u.searchParams.delete("byteend");
      return u.toString();
    }
  } catch {}
  return urlStr;
}

function guessLabel(urlStr, contentType, isPlaylist) {
  try {
    const u = new URL(urlStr);
    const name = decodeURIComponent(u.pathname.split("/").filter(Boolean).pop() || u.hostname);
    if (isPlaylist) return `[Stream] ${name}`;
    return name;
  } catch {
    return contentType || "media";
  }
}

function addDetectedMedia(tabId, entry) {
  if (tabId < 0) return;
  const list = getTabList(tabId);
  const existing = list.find((item) => item.url === entry.url);
  if (existing) {
    if (!existing.size && entry.size) existing.size = entry.size;
    return;
  }

  const tabMeta = getTabMeta(tabId);
  if (!entry.thumbnail && tabMeta.thumbnail) entry.thumbnail = tabMeta.thumbnail;
  if (!entry.duration && tabMeta.duration && entry.type !== "audio") entry.duration = tabMeta.duration;

  list.unshift(entry);
  if (list.length > MAX_ITEMS_PER_TAB) list.length = MAX_ITEMS_PER_TAB;
  updateBadge(tabId);
}

// Detect media responses at the network level (non-DRM HTTP/HTTPS & playlists)
chrome.webRequest.onHeadersReceived.addListener(
  (details) => {
    if (details.tabId < 0) return;
    const url = details.url;
    if (!url.startsWith("http://") && !url.startsWith("https://")) return;
    if (url.startsWith(BRIDGE_URL)) return;

    const headers = details.responseHeaders || [];
    let contentType = "";
    let contentLength = 0;

    for (const h of headers) {
      const name = (h.name || "").toLowerCase();
      if (name === "content-type") contentType = (h.value || "").toLowerCase().split(";")[0].trim();
      if (name === "content-length") contentLength = parseInt(h.value || "0", 10) || 0;
    }

    const path = getCleanPath(url);
    const isPlaylist =
      path.endsWith(".m3u8") ||
      path.endsWith(".mpd") ||
      contentType.includes("mpegurl") ||
      contentType.includes("dash+xml");

    const isDirectVideo =
      contentType.startsWith("video/") ||
      /\.(mp4|mkv|webm|mov|avi|flv|m4v)$/.test(path);

    const isDirectAudio =
      contentType.startsWith("audio/") ||
      /\.(mp3|m4a|flac|wav|aac|ogg)$/.test(path);

    if (!isPlaylist && !isDirectVideo && !isDirectAudio) return;
    if (path.endsWith(".ts") || path.endsWith(".m4s")) return;
    if (!isPlaylist && contentLength > 0 && contentLength < MIN_DIRECT_MEDIA_BYTES) return;

    const cleanUrl = isPlaylist ? url : normalizeMediaUrl(url);
    addDetectedMedia(details.tabId, {
      url: cleanUrl,
      mode: isPlaylist ? "ytdlp" : "direct",
      type: isPlaylist ? "stream" : isDirectVideo ? "video" : "audio",
      size: cleanUrl !== url ? 0 : contentLength,
      label: guessLabel(cleanUrl, contentType, isPlaylist),
      thumbnail: "",
      duration: 0,
      time: Date.now()
    });
  },
  { urls: ["http://*/*", "https://*/*"] },
  ["responseHeaders"]
);

chrome.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (changeInfo.status === "loading" && changeInfo.url) {
    mediaByTab.delete(tabId);
    metaByTab.delete(tabId);
    updateBadge(tabId);
  }
});

chrome.tabs.onRemoved.addListener((tabId) => {
  mediaByTab.delete(tabId);
  metaByTab.delete(tabId);
});

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message.type === "HOANGIDM_PING") {
    fetch(`${BRIDGE_URL}/ping`)
      .then((res) => res.json())
      .then((data) => sendResponse({ ok: Boolean(data && data.ok) }))
      .catch(() => sendResponse({ ok: false }));
    return true;
  }

  if (message.type === "HOANGIDM_VIDEO_META") {
    const tabId = sender.tab?.id ?? -1;
    if (tabId >= 0) {
      const meta = getTabMeta(tabId);
      if (message.thumbnail) meta.thumbnail = message.thumbnail;
      if (message.duration > 0) meta.duration = message.duration;
      if (message.resolution) meta.resolution = message.resolution;
      if (message.title) meta.title = message.title;

      // Update any matching or existing detected media items on this tab
      const list = getTabList(tabId);
      for (const item of list) {
        if (message.src && item.url === message.src) {
          if (message.thumbnail) item.thumbnail = message.thumbnail;
          if (message.duration > 0) item.duration = message.duration;
          if (message.resolution) item.resolution = message.resolution;
        } else if (item.type !== "audio") {
          if (!item.thumbnail && message.thumbnail) item.thumbnail = message.thumbnail;
          if (!item.duration && message.duration > 0) item.duration = message.duration;
        }
      }
    }
    return false;
  }

  if (message.type === "HOANGIDM_GET_TAB_MEDIA") {
    const tabId = message.tabId ?? sender.tab?.id ?? -1;
    sendResponse({
      items: mediaByTab.get(tabId) || [],
      meta: metaByTab.get(tabId) || { thumbnail: "", duration: 0, resolution: "", title: "" }
    });
    return false;
  }

  if (message.type === "HOANGIDM_CLEAR_TAB_MEDIA") {
    const tabId = message.tabId ?? -1;
    mediaByTab.delete(tabId);
    updateBadge(tabId);
    sendResponse({ ok: true });
    return false;
  }

  if (message.type === "HOANGIDM_ADD") {
    const payload = {
      url: message.url,
      title: message.title || "",
      mode: message.mode || "direct",
      quality: message.quality || "best",
      referer: message.referer || sender.tab?.url || "",
      thumbnail: message.thumbnail || "",
      duration: Number.isFinite(message.duration) && message.duration > 0 ? Math.round(message.duration) : 0,
      resolution: message.resolution || ""
    };

    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 1200);

    fetch(`${BRIDGE_URL}/add`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
      signal: controller.signal
    })
      .then((res) => res.json())
      .then((data) => { clearTimeout(timer); sendResponse(data); })
      .catch(() => {
        clearTimeout(timer);
        const protoPayload = {
          url: payload.url,
          title: payload.title,
          mode: payload.mode,
          quality: payload.quality,
          referer: payload.referer
        };
        // Avoid passing large base64 data URIs inside Windows hoangidm:// URLs
        if (payload.thumbnail && (payload.thumbnail.startsWith("http://") || payload.thumbnail.startsWith("https://"))) {
          protoPayload.thumbnail = payload.thumbnail;
        }
        if (payload.duration > 0) protoPayload.duration = String(payload.duration);
        if (payload.resolution) protoPayload.resolution = payload.resolution;
        const params = new URLSearchParams(protoPayload);
        sendResponse({ ok: true, launched: true, protoUrl: `hoangidm://add?${params.toString()}` });
      });
    return true;
  }
});
