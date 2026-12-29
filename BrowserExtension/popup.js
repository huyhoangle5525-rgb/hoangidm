const statusEl = document.getElementById("status");
const toggleEl = document.getElementById("toggleBtn");
const mediaListEl = document.getElementById("mediaList");
const sendPageBtn = document.getElementById("sendPageBtn");
const clearBtn = document.getElementById("clearBtn");
const pageThumbEl = document.getElementById("pageThumb");
const pageTitleEl = document.getElementById("pageTitle");
const pageMetaEl = document.getElementById("pageMeta");

let currentTab = null;
let currentPageMeta = null;

function formatBytes(bytes) {
  if (!bytes || bytes <= 0) return "Chưa rõ dung lượng";
  const units = ["B", "KB", "MB", "GB"];
  let val = bytes;
  let i = 0;
  while (val >= 1024 && i < units.length - 1) {
    val /= 1024;
    i++;
  }
  return `${val.toFixed(val >= 100 ? 0 : 1)} ${units[i]}`;
}

function formatDuration(sec) {
  if (!sec || sec <= 0) return "";
  const s = Math.round(sec);
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  const r = s % 60;
  if (h > 0) return `${h}:${String(m).padStart(2, "0")}:${String(r).padStart(2, "0")}`;
  return `${String(m).padStart(2, "0")}:${String(r).padStart(2, "0")}`;
}

function isValidPreviewUrl(url) {
  if (!url) return false;
  return url.startsWith("http://") || url.startsWith("https://") || url.startsWith("data:image/");
}

function fillThumb(container, thumbnailUrl, fallbackIcon, durationSec) {
  container.innerHTML = "";
  if (isValidPreviewUrl(thumbnailUrl)) {
    const img = document.createElement("img");
    img.referrerPolicy = "no-referrer";
    img.src = thumbnailUrl;
    img.alt = "preview";
    img.onerror = () => {
      container.innerHTML = "";
      container.textContent = fallbackIcon;
      if (durationSec > 0) appendDurationPill(container, durationSec);
    };
    container.appendChild(img);
  } else {
    container.textContent = fallbackIcon;
  }

  if (durationSec > 0) appendDurationPill(container, durationSec);
}

function appendDurationPill(container, durationSec) {
  const pill = document.createElement("span");
  pill.className = "duration-pill";
  pill.textContent = formatDuration(durationSec);
  container.appendChild(pill);
}

function sendToApp(url, title, mode, btn, metaOverride) {
  const original = btn.textContent;
  btn.textContent = "Đang gửi...";
  const referer = currentTab?.url || "";
  const m = metaOverride || currentPageMeta || {};
  chrome.runtime.sendMessage({
    type: "HOANGIDM_ADD",
    url,
    title,
    mode,
    referer,
    thumbnail: m.thumbnail || "",
    duration: m.duration || 0,
    resolution: m.resolution || ""
  }, (resp) => {
    if (resp && resp.launched && resp.protoUrl) {
      // Open in active tab so Chrome reliably triggers the Windows hoangidm:// protocol dialog
      chrome.tabs.create({ url: resp.protoUrl, active: true });
      btn.textContent = "Đang mở app...";
    } else {
      btn.textContent = resp && resp.ok ? "✓ Đã gửi" : "Lỗi";
    }
    setTimeout(() => { btn.textContent = original; }, 1600);
  });
}

function renderPageCard(tab, meta) {
  pageTitleEl.textContent = meta?.title || tab.title || tab.url;
  const parts = ["yt-dlp"];
  const dur = formatDuration(meta?.duration);
  if (dur) parts.push(dur);
  if (meta?.resolution) parts.push(meta.resolution);
  pageMetaEl.textContent = parts.join(" • ");

  fillThumb(pageThumbEl, meta?.thumbnail || "", "🎬", meta?.duration || 0);
}

function renderList(items, fallbackMeta) {
  mediaListEl.innerHTML = "";
  if (!items || items.length === 0) {
    const empty = document.createElement("div");
    empty.className = "empty";
    empty.textContent = "Chưa phát hiện file media nào. Hãy nhấn Play video trên trang.";
    mediaListEl.appendChild(empty);
    return;
  }

  for (const item of items) {
    const row = document.createElement("div");
    row.className = "item";

    const thumb = document.createElement("div");
    thumb.className = "thumb-wrap";
    const icon = item.type === "audio" ? "🎵" : "🎬";
    const thumbUrl = item.thumbnail || (item.type !== "audio" ? fallbackMeta?.thumbnail : "");
    const dur = item.duration || (item.type !== "audio" ? fallbackMeta?.duration : 0);
    fillThumb(thumb, thumbUrl, icon, dur);

    const info = document.createElement("div");
    info.className = "item-info";

    const name = document.createElement("div");
    name.className = "item-name";
    name.textContent = item.label || item.url;
    name.title = item.url;

    const meta = document.createElement("div");
    meta.className = "item-meta";
    const typeLabel = item.type === "stream" ? "Stream" : item.type === "audio" ? "Audio" : "Video";
    const details = [typeLabel, formatBytes(item.size)];
    const durStr = formatDuration(dur);
    if (durStr) details.push(durStr);
    meta.textContent = details.join(" • ");

    info.appendChild(name);
    info.appendChild(meta);

    const btn = document.createElement("button");
    btn.className = "dl-btn";
    btn.textContent = "⬇ Tải";
    btn.addEventListener("click", () => {
      sendToApp(item.url, currentTab?.title || "", item.mode, btn, {
        thumbnail: thumbUrl || "",
        duration: dur || 0,
        resolution: item.resolution || fallbackMeta?.resolution || ""
      });
    });

    row.appendChild(thumb);
    row.appendChild(info);
    row.appendChild(btn);
    mediaListEl.appendChild(row);
  }
}

async function scrapeTabLive(tabId) {
  // First try asking the content script directly
  const fromContent = await new Promise((resolve) => {
    chrome.tabs.sendMessage(tabId, { type: "HOANGIDM_SCRAPE_NOW" }, (resp) => {
      if (chrome.runtime.lastError || !resp) resolve(null);
      else resolve(resp);
    });
  });
  if (fromContent && (fromContent.thumbnail || fromContent.duration > 0)) return fromContent;

  // Fallback: execute quick metadata scrape (works even on tabs opened before Reload)
  try {
    const [result] = await chrome.scripting.executeScript({
      target: { tabId },
      func: () => {
        const og = document.querySelector('meta[property="og:image"], meta[name="twitter:image"]');
        let thumb = og?.getAttribute("content") || "";
        const video = document.querySelector("video");
        let duration = 0;
        let resolution = "";
        if (video) {
          if (video.poster) thumb = video.poster;
          if (Number.isFinite(video.duration) && video.duration > 0) duration = Math.round(video.duration);
          if (video.videoWidth && video.videoHeight) resolution = `${video.videoWidth}×${video.videoHeight}`;
          if (!thumb && video.readyState >= 2 && video.videoWidth && video.videoHeight) {
            try {
              const c = document.createElement("canvas");
              c.width = 160;
              c.height = Math.max(90, Math.round((video.videoHeight / video.videoWidth) * 160));
              c.getContext("2d")?.drawImage(video, 0, 0, c.width, c.height);
              thumb = c.toDataURL("image/jpeg", 0.72);
            } catch {}
          }
        }
        return { thumbnail: thumb, duration, resolution, title: document.title || "" };
      }
    });
    return result?.result || fromContent;
  } catch {
    return fromContent;
  }
}

chrome.storage.local.get({ showFloatingButton: true }, (data) => {
  toggleEl.checked = data.showFloatingButton !== false;
});

toggleEl.addEventListener("change", () => {
  chrome.storage.local.set({ showFloatingButton: toggleEl.checked });
});

chrome.runtime.sendMessage({ type: "HOANGIDM_PING" }, (resp) => {
  if (resp && resp.ok) {
    statusEl.textContent = "● Đã kết nối";
    statusEl.className = "status online";
  } else {
    statusEl.textContent = "○ Chưa mở app";
    statusEl.className = "status offline";
  }
});

chrome.tabs.query({ active: true, currentWindow: true }, async (tabs) => {
  currentTab = tabs[0] || null;
  if (!currentTab) {
    renderList([], null);
    return;
  }

  const bgData = await new Promise((resolve) => {
    chrome.runtime.sendMessage({ type: "HOANGIDM_GET_TAB_MEDIA", tabId: currentTab.id }, (resp) => {
      resolve(resp || { items: [], meta: null });
    });
  });

  // Render immediately with cached data, then enrich with live scrape
  currentPageMeta = bgData.meta || null;
  renderPageCard(currentTab, bgData.meta);
  renderList(bgData.items || [], bgData.meta);

  if (currentTab.url && currentTab.url.startsWith("http")) {
    const liveMeta = await scrapeTabLive(currentTab.id);
    if (liveMeta) {
      const mergedMeta = {
        thumbnail: liveMeta.thumbnail || bgData.meta?.thumbnail || "",
        duration: liveMeta.duration || bgData.meta?.duration || 0,
        resolution: liveMeta.resolution || bgData.meta?.resolution || "",
        title: liveMeta.title || bgData.meta?.title || currentTab.title || ""
      };
      currentPageMeta = mergedMeta;
      renderPageCard(currentTab, mergedMeta);
      renderList(bgData.items || [], mergedMeta);
    }
  }

  sendPageBtn.addEventListener("click", () => {
    if (!currentTab.url || !currentTab.url.startsWith("http")) return;
    sendToApp(currentTab.url, currentTab.title || "", "ytdlp", sendPageBtn);
  });

  clearBtn.addEventListener("click", () => {
    chrome.runtime.sendMessage({ type: "HOANGIDM_CLEAR_TAB_MEDIA", tabId: currentTab.id }, () => {
      renderList([], null);
    });
  });
});
