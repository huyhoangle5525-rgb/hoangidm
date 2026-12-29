(() => {
  let enabled = true;
  const attachedVideos = new WeakSet();
  const activeWidgets = new Map();

  chrome.storage.local.get({ showFloatingButton: true }, (data) => {
    enabled = data.showFloatingButton !== false;
    if (enabled) scanVideos();
  });

  chrome.storage.onChanged.addListener((changes) => {
    if (changes.showFloatingButton) {
      enabled = changes.showFloatingButton.newValue !== false;
      for (const [, widget] of activeWidgets) {
        widget.style.display = enabled ? "" : "none";
      }
      if (enabled) scanVideos();
    }
  });

  function formatDuration(sec) {
    if (!sec || sec <= 0) return "";
    const s = Math.round(sec);
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const r = s % 60;
    if (h > 0) return `${h}:${String(m).padStart(2, "0")}:${String(r).padStart(2, "0")}`;
    return `${String(m).padStart(2, "0")}:${String(r).padStart(2, "0")}`;
  }

  function formatBytes(bytes) {
    if (!bytes || bytes <= 0) return "";
    const units = ["B", "KB", "MB", "GB"];
    let val = bytes;
    let i = 0;
    while (val >= 1024 && i < units.length - 1) {
      val /= 1024;
      i++;
    }
    return `${val.toFixed(val >= 100 ? 0 : 1)} ${units[i]}`;
  }

  function resolveAbsoluteUrl(raw) {
    if (!raw) return "";
    try {
      const u = new URL(raw, location.href);
      return (u.protocol === "http:" || u.protocol === "https:") ? u.href : "";
    } catch {
      return "";
    }
  }

  function getYouTubeThumb(video) {
    try {
      const info = resolveVideoInfo(video);
      const candidates = [info?.url || "", location.href];
      for (const c of candidates) {
        const m = c.match(/(?:youtube\.com\/(?:watch\?.*?v=|shorts\/|embed\/)|youtu\.be\/)([A-Za-z0-9_-]{11})/);
        if (m && m[1]) return `https://i.ytimg.com/vi/${m[1]}/hqdefault.jpg`;
      }
    } catch {}
    return "";
  }

  function getPagePoster() {
    const selectors = [
      'meta[property="og:image"]',
      'meta[name="twitter:image"]',
      'meta[property="og:image:secure_url"]',
      'link[rel="image_src"]'
    ];
    for (const sel of selectors) {
      const el = document.querySelector(sel);
      const abs = resolveAbsoluteUrl(el?.getAttribute("content") || el?.getAttribute("href") || "");
      if (abs) return abs;
    }
    return "";
  }

  function captureVideoFrame(video) {
    try {
      if (!video || video.readyState < 2 || !video.videoWidth || !video.videoHeight) return "";
      const w = 160;
      const h = Math.max(90, Math.round((video.videoHeight / video.videoWidth) * w));
      const canvas = document.createElement("canvas");
      canvas.width = w;
      canvas.height = h;
      const ctx = canvas.getContext("2d");
      if (!ctx) return "";
      ctx.drawImage(video, 0, 0, w, h);
      return canvas.toDataURL("image/jpeg", 0.72);
    } catch {
      return "";
    }
  }

  function getBestThumbnail(video) {
    const posterAbs = resolveAbsoluteUrl(video?.getAttribute("poster") || "");
    if (posterAbs) return posterAbs;
    const ytThumb = getYouTubeThumb(video);
    if (ytThumb) return ytThumb;
    const frame = captureVideoFrame(video);
    if (frame) return frame;
    return getPagePoster();
  }

  function resolveVideoInfo(video) {
    // Never touch DRM/EME-protected streams
    if (video.mediaKeys) return null;

    let src = video.currentSrc || video.getAttribute("src") || "";
    if (!src) {
      const source = video.querySelector("source[src]");
      if (source) src = source.getAttribute("src") || "";
    }

    if (src.startsWith("http://") || src.startsWith("https://")) {
      return { url: src, mode: "direct", title: document.title || "" };
    }

    // For non-DRM public pages using blob:/MSE, try grabbing a real video link if on a feed/homepage
    if (location.href.startsWith("http://") || location.href.startsWith("https://")) {
      let pageUrl = location.href;
      try {
        const u = new URL(location.href);
        if ((u.hostname.includes("youtube.com") || u.hostname.includes("youtu.be")) &&
            (u.pathname === "/" || u.pathname === "")) {
          // Look for nearest /watch?v= or /shorts/ anchor inside parent card or main page
          const card = video.closest("ytd-rich-item-renderer, ytd-video-renderer, ytd-grid-video-renderer, ytd-reel-item-renderer, ytd-watch-flexy");
          const link = card?.querySelector('a[href*="/watch?v="], a[href*="/shorts/"]') ||
                       document.querySelector('ytd-watch-flexy a[href*="/watch?v="]');
          if (link?.href) pageUrl = link.href;
        }
      } catch {}
      return { url: pageUrl, mode: "ytdlp", title: document.title || "" };
    }

    return null;
  }

  function collectPageMeta() {
    const videos = Array.from(document.querySelectorAll("video")).filter((v) => !v.mediaKeys);
    videos.sort((a, b) => {
      const ra = a.getBoundingClientRect();
      const rb = b.getBoundingClientRect();
      return (rb.width * rb.height) - (ra.width * ra.height);
    });
    const main = videos[0] || null;

    let src = "";
    let duration = 0;
    let resolution = "";
    if (main) {
      src = main.currentSrc || main.getAttribute("src") || "";
      if (!src) {
        const source = main.querySelector("source[src]");
        if (source) src = source.getAttribute("src") || "";
      }
      duration = Number.isFinite(main.duration) && main.duration > 0 ? Math.round(main.duration) : 0;
      if (main.videoWidth && main.videoHeight) {
        resolution = `${main.videoWidth}×${main.videoHeight}`;
      }
    }

    return {
      src: (src.startsWith("http://") || src.startsWith("https://")) ? src : "",
      thumbnail: getBestThumbnail(main),
      duration,
      resolution,
      title: document.title || ""
    };
  }

  function reportVideoMeta(video) {
    if (video.mediaKeys) return;
    const duration = Number.isFinite(video.duration) && video.duration > 0 ? Math.round(video.duration) : 0;
    const resolution = (video.videoWidth && video.videoHeight)
      ? `${video.videoWidth}×${video.videoHeight}`
      : "";
    let src = video.currentSrc || video.getAttribute("src") || "";
    if (!src) {
      const source = video.querySelector("source[src]");
      if (source) src = source.getAttribute("src") || "";
    }

    chrome.runtime.sendMessage({
      type: "HOANGIDM_VIDEO_META",
      src: (src.startsWith("http://") || src.startsWith("https://")) ? src : "",
      thumbnail: getBestThumbnail(video),
      duration,
      resolution,
      title: document.title || ""
    });
  }

  function createWidget(video) {
    const root = document.createElement("div");
    Object.assign(root.style, {
      position: "fixed",
      zIndex: "2147483647",
      fontFamily: "Segoe UI, system-ui, sans-serif",
      opacity: "0",
      pointerEvents: "none",
      transition: "opacity 0.15s ease",
      display: "flex",
      flexDirection: "column",
      alignItems: "flex-end",
      gap: "6px"
    });

    // Compact pill button with crisp inline SVG arrow
    const pill = document.createElement("button");
    pill.type = "button";
    pill.innerHTML = `<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="flex-shrink:0"><path d="M12 4v12"/><path d="m7 11 5 5 5-5"/><path d="M5 20h14"/></svg><span>HoangIDM</span>`;
    Object.assign(pill.style, {
      display: "inline-flex",
      alignItems: "center",
      gap: "5px",
      padding: "6px 11px",
      borderRadius: "6px",
      border: "1px solid rgba(255, 255, 255, 0.14)",
      background: "rgba(16, 16, 18, 0.90)",
      color: "#F4F4F5",
      fontSize: "11.5px",
      fontWeight: "500",
      cursor: "pointer",
      boxShadow: "0 4px 14px rgba(0, 0, 0, 0.4)",
      backdropFilter: "blur(12px)",
      lineHeight: "1.2"
    });

    // Expandable Linear-style dark hairline card
    const card = document.createElement("div");
    Object.assign(card.style, {
      display: "none",
      width: "282px",
      padding: "11px",
      borderRadius: "8px",
      border: "1px solid #2A2A31",
      background: "#121215",
      color: "#F4F4F5",
      boxShadow: "0 16px 36px rgba(0, 0, 0, 0.6)",
      fontVariantNumeric: "tabular-nums"
    });

    const topRow = document.createElement("div");
    Object.assign(topRow.style, {
      display: "flex",
      gap: "9px",
      alignItems: "center",
      marginBottom: "8px"
    });

    const thumbBox = document.createElement("div");
    Object.assign(thumbBox.style, {
      position: "relative",
      width: "76px",
      height: "44px",
      borderRadius: "7px",
      overflow: "hidden",
      flexShrink: "0",
      background: "#0B1222",
      border: "1px solid #334155",
      display: "flex",
      alignItems: "center",
      justifyContent: "center",
      fontSize: "18px"
    });

    const metaCol = document.createElement("div");
    Object.assign(metaCol.style, { flex: "1", minWidth: "0" });

    const titleEl = document.createElement("div");
    Object.assign(titleEl.style, {
      fontSize: "12px",
      fontWeight: "500",
      whiteSpace: "nowrap",
      overflow: "hidden",
      textOverflow: "ellipsis",
      color: "#F4F4F5"
    });

    const infoEl = document.createElement("div");
    Object.assign(infoEl.style, {
      fontSize: "10.5px",
      color: "#808089",
      marginTop: "3px",
      lineHeight: "1.35"
    });

    metaCol.appendChild(titleEl);
    metaCol.appendChild(infoEl);
    topRow.appendChild(thumbBox);
    topRow.appendChild(metaCol);

    const actionRow = document.createElement("div");
    Object.assign(actionRow.style, {
      display: "flex",
      gap: "6px",
      alignItems: "center"
    });

    const qualitySelect = document.createElement("select");
    Object.assign(qualitySelect.style, {
      flex: "1",
      padding: "6px 8px",
      borderRadius: "6px",
      border: "1px solid #2A2A31",
      background: "#1A1A1F",
      color: "#F4F4F5",
      fontSize: "11.5px",
      outline: "none",
      cursor: "pointer"
    });
    [
      ["best", "Tốt nhất"],
      ["1080p", "1080p Full HD"],
      ["720p", "720p HD"],
      ["audio", "Chỉ âm thanh (MP3)"]
    ].forEach(([value, label]) => {
      const opt = document.createElement("option");
      opt.value = value;
      opt.textContent = label;
      qualitySelect.appendChild(opt);
    });

    const dlBtn = document.createElement("button");
    dlBtn.type = "button";
    dlBtn.textContent = "Tải ngay";
    Object.assign(dlBtn.style, {
      padding: "6px 12px",
      borderRadius: "6px",
      border: "1px solid #7A86EA",
      background: "#5E6AD2",
      color: "#FFFFFF",
      fontSize: "11.5px",
      fontWeight: "500",
      cursor: "pointer",
      whiteSpace: "nowrap"
    });

    actionRow.appendChild(qualitySelect);
    actionRow.appendChild(dlBtn);
    card.appendChild(topRow);
    card.appendChild(actionRow);
    root.appendChild(pill);
    root.appendChild(card);

    let expanded = false;
    let hideTimer = null;
    let cachedSize = 0;

    function refreshCardContent() {
      const info = resolveVideoInfo(video);
      if (!info) return;

      const thumbUrl = getBestThumbnail(video);
      const duration = Number.isFinite(video.duration) && video.duration > 0 ? Math.round(video.duration) : 0;
      const resolution = (video.videoWidth && video.videoHeight)
        ? `${video.videoWidth}×${video.videoHeight}`
        : "";

      thumbBox.innerHTML = "";
      if (thumbUrl) {
        const img = document.createElement("img");
        img.referrerPolicy = "no-referrer";
        img.src = thumbUrl;
        Object.assign(img.style, { width: "100%", height: "100%", objectFit: "cover", display: "block" });
        img.onerror = () => {
          thumbBox.innerHTML = "";
          thumbBox.textContent = "🎬";
        };
        thumbBox.appendChild(img);
      } else {
        thumbBox.textContent = "🎬";
      }

      if (duration > 0) {
        const durPill = document.createElement("span");
        durPill.textContent = formatDuration(duration);
        Object.assign(durPill.style, {
          position: "absolute",
          right: "3px",
          bottom: "3px",
          background: "rgba(15, 23, 42, 0.9)",
          color: "#F8FAFC",
          fontSize: "9px",
          fontWeight: "600",
          padding: "1px 4px",
          borderRadius: "4px"
        });
        thumbBox.appendChild(durPill);
      }

      titleEl.textContent = document.title || "Video";
      const parts = [];
      parts.push(info.mode === "direct" ? "Video trực tiếp" : "Stream (yt-dlp)");
      if (resolution) parts.push(resolution);
      const durStr = formatDuration(duration);
      if (durStr) parts.push(durStr);
      if (cachedSize > 0) parts.push(formatBytes(cachedSize));
      infoEl.textContent = parts.join(" • ");

      // Fetch detected file size from background if available
      chrome.runtime.sendMessage({ type: "HOANGIDM_GET_TAB_MEDIA" }, (resp) => {
        const items = resp?.items || [];
        const match = items.find((i) => i.url === info.url) || items.find((i) => i.size > 0 && i.type === "video");
        if (match && match.size > 0 && match.size !== cachedSize) {
          cachedSize = match.size;
          const updated = [info.mode === "direct" ? "Video trực tiếp" : "Stream (yt-dlp)"];
          if (resolution) updated.push(resolution);
          if (durStr) updated.push(durStr);
          updated.push(formatBytes(cachedSize));
          infoEl.textContent = updated.join(" • ");
        }
      });
    }

    const updatePosition = () => {
      if (!enabled || !document.body.contains(video)) {
        root.style.opacity = "0";
        root.style.pointerEvents = "none";
        return;
      }
      const rect = video.getBoundingClientRect();
      if (rect.width < 180 || rect.height < 100 || rect.bottom < 0 || rect.top > window.innerHeight) {
        root.style.opacity = "0";
        root.style.pointerEvents = "none";
        return;
      }
      root.style.top = `${Math.max(8, rect.top + 10)}px`;
      root.style.right = `${Math.max(8, window.innerWidth - rect.right + 12)}px`;
    };

    const showPill = () => {
      if (!enabled) return;
      const info = resolveVideoInfo(video);
      if (!info) return;
      clearTimeout(hideTimer);
      if (!root.isConnected) document.body.appendChild(root);
      updatePosition();
      root.style.opacity = "1";
      root.style.pointerEvents = "auto";
    };

    const setExpanded = (state) => {
      expanded = state;
      card.style.display = expanded ? "block" : "none";
      if (expanded) refreshCardContent();
    };

    const scheduleHide = () => {
      clearTimeout(hideTimer);
      hideTimer = setTimeout(() => {
        if (!root.matches(":hover") && !video.matches(":hover") && document.activeElement !== qualitySelect) {
          root.style.opacity = "0";
          root.style.pointerEvents = "none";
          setExpanded(false);
        }
      }, 300);
    };

    pill.addEventListener("mouseenter", () => {
      clearTimeout(hideTimer);
      pill.style.background = "#5E6AD2";
      pill.style.color = "#FFFFFF";
      setExpanded(true);
    });

    pill.addEventListener("click", (e) => {
      e.preventDefault();
      e.stopPropagation();
      setExpanded(!expanded);
    });

    root.addEventListener("mouseenter", () => clearTimeout(hideTimer));
    root.addEventListener("mouseleave", () => {
      pill.style.background = "rgba(16, 16, 18, 0.90)";
      pill.style.color = "#F4F4F5";
      scheduleHide();
    });

    dlBtn.addEventListener("click", (e) => {
      e.preventDefault();
      e.stopPropagation();
      const info = resolveVideoInfo(video);
      if (!info) return;

      const selectedQuality = qualitySelect.value || "best";
      dlBtn.textContent = "Đang gửi...";
      dlBtn.disabled = true;

      let finished = false;
      const finish = (label, delay = 1800) => {
        if (finished) return;
        finished = true;
        dlBtn.textContent = label;
        dlBtn.disabled = false;
        setTimeout(() => { dlBtn.textContent = "Tải ngay"; }, delay);
      };

      // Safety timeout so the button never stays stuck on "Đang gửi..."
      const safetyTimer = setTimeout(() => finish("Quá giờ (thử F5)", 2400), 3500);

      // Prefer a real captured media/stream URL (.mp4 / .m3u8 / .mpd) over an unsupported embed iframe URL,
      // EXCEPT on platforms whose raw CDN URLs are video-only DASH tracks (Facebook, Instagram, TikTok, YouTube, X) —
      // for those, always send the page URL to yt-dlp so video + audio get merged together with full sound!
      const isDashAudioSplitPlatform = (() => {
        try {
          const h = new URL(info.url).hostname.toLowerCase();
          return h.includes("facebook.com") ||
                 h.includes("instagram.com") ||
                 h.includes("tiktok.com") ||
                 h.includes("youtube.com") ||
                 h.includes("youtu.be") ||
                 h.includes("twitter.com") ||
                 h.includes("x.com");
        } catch { return false; }
      })();

      const previewThumb = getBestThumbnail(video);
      const previewDuration = Number.isFinite(video.duration) && video.duration > 0 ? Math.round(video.duration) : 0;
      const previewResolution = (video.videoWidth && video.videoHeight)
        ? `${video.videoWidth}×${video.videoHeight}`
        : "";

      const sendAdd = (targetUrl, targetMode) => {
        try {
          chrome.runtime.sendMessage(
            {
              type: "HOANGIDM_ADD",
              url: targetUrl,
              title: info.title,
              mode: targetMode,
              quality: selectedQuality,
              referer: location.href,
              thumbnail: previewThumb,
              duration: previewDuration,
              resolution: previewResolution
            },
            (resp) => {
              clearTimeout(safetyTimer);
              if (chrome.runtime.lastError) {
                finish("Hãy F5 trang", 2400);
                return;
              }
              if (resp && resp.launched && resp.protoUrl) {
                const a = document.createElement("a");
                a.href = resp.protoUrl;
                a.style.display = "none";
                document.body.appendChild(a);
                a.click();
                a.remove();
                finish("Đang mở app...");
              } else {
                finish(resp && resp.ok ? "✓ Đã gửi" : "Lỗi");
              }
            }
          );
        } catch {
          clearTimeout(safetyTimer);
          finish("Hãy F5 trang", 2400);
        }
      };

      try {
        chrome.runtime.sendMessage({ type: "HOANGIDM_GET_TAB_MEDIA" }, (tabResp) => {
          if (chrome.runtime.lastError) {
            clearTimeout(safetyTimer);
            finish("Hãy F5 trang", 2400);
            return;
          }
          let targetUrl = info.url;
          let targetMode = info.mode;

          if (!isDashAudioSplitPlatform && targetMode === "ytdlp" && tabResp && Array.isArray(tabResp.items) && tabResp.items.length > 0) {
            const directVideo = tabResp.items.find((i) => i.type === "video");
            const stream = tabResp.items.find((i) => i.type === "stream");
            const bestMatch = directVideo || stream;
            if (bestMatch) {
              targetUrl = bestMatch.url;
              targetMode = bestMatch.mode || (bestMatch.type === "stream" ? "ytdlp" : "direct");
            }
          }

          sendAdd(targetUrl, targetMode);
        });
      } catch {
        clearTimeout(safetyTimer);
        finish("Hãy F5 trang", 2400);
      }
    });

    video.addEventListener("mouseenter", showPill);
    video.addEventListener("mousemove", showPill);
    video.addEventListener("mouseleave", scheduleHide);
    video.addEventListener("loadedmetadata", () => reportVideoMeta(video));
    video.addEventListener("loadeddata", () => reportVideoMeta(video));
    video.addEventListener("durationchange", () => reportVideoMeta(video));
    video.addEventListener("play", () => reportVideoMeta(video));

    document.addEventListener("mousemove", (e) => {
      if (!enabled || !document.body.contains(video)) return;
      const r = video.getBoundingClientRect();
      if (r.width >= 180 && r.height >= 100 &&
          e.clientX >= r.left && e.clientX <= r.right &&
          e.clientY >= r.top && e.clientY <= r.bottom) {
        showPill();
      }
    }, { passive: true });

    window.addEventListener("scroll", updatePosition, { passive: true });
    window.addEventListener("resize", updatePosition, { passive: true });

    activeWidgets.set(video, root);
    if (video.readyState >= 1) reportVideoMeta(video);

    // Show subtle pill immediately when video is visible on screen
    setTimeout(() => {
      const r = video.getBoundingClientRect();
      if (enabled && r.width >= 180 && r.height >= 100) showPill();
    }, 600);
  }

  function scanVideos() {
    document.querySelectorAll("video").forEach((video) => {
      if (attachedVideos.has(video)) return;
      attachedVideos.add(video);
      createWidget(video);
    });
  }

  chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
    if (message.type === "HOANGIDM_SCRAPE_NOW") {
      sendResponse(collectPageMeta());
      return false;
    }
  });

  const initialMeta = collectPageMeta();
  if (initialMeta.thumbnail || initialMeta.duration > 0) {
    chrome.runtime.sendMessage({ type: "HOANGIDM_VIDEO_META", ...initialMeta });
  }

  const observer = new MutationObserver(() => scanVideos());
  observer.observe(document.documentElement, { childList: true, subtree: true });
  scanVideos();
})();
