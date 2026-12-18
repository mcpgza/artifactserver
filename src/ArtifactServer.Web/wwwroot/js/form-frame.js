// Parent-side bridge for sandboxed form iframes (see Components/Shared/FormFrame.razor and
// ArtifactServer.Application.Forms.FormDocumentBuilder for the iframe side).
// Registered once per page load; works across Blazor enhanced navigation because frames are looked up per message.
(function () {
  'use strict';
  if (window.__artifactServerFrameBridge) return;
  window.__artifactServerFrameBridge = true;

  var P = 'artifactserver:';

  function frameFor(source) {
    var frames = document.querySelectorAll('iframe[data-artifactserver-slug], iframe[data-artifactserver-submit]');
    for (var i = 0; i < frames.length; i++) if (frames[i].contentWindow === source) return frames[i];
    return null;
  }

  // Embedded mode (/embed/{slug} framed by a host page, see wwwroot/embed.js). The server writes the host origin
  // into data-artifactserver-embed-origin only when it is on ArtifactServer:EmbedAllowedOrigins, and messages are
  // posted with exactly that target origin, so no other page receives them.
  function embedHost() {
    if (window.parent === window) return null;
    var el = document.querySelector('[data-artifactserver-embed-origin]');
    var origin = el && el.getAttribute('data-artifactserver-embed-origin');
    return origin ? { el: el, origin: origin } : null;
  }
  function toHost(msg) {
    var host = embedHost();
    if (host) window.parent.postMessage(msg, host.origin);
  }
  function watchEmbedHeight() {
    var host = embedHost();
    if (!host || host.el.__artifactServerObserved) return;
    host.el.__artifactServerObserved = true;
    var last = -1;
    var report = function () {
      var h = Math.ceil(host.el.getBoundingClientRect().height);
      if (h !== last) { last = h; toHost({ type: P + 'embed-height', height: h }); }
    };
    if (typeof ResizeObserver === 'function') new ResizeObserver(report).observe(host.el);
    report();
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', watchEmbedHeight);
  else watchEmbedHeight();

  function reply(frame, target, ok, message) {
    // The sandboxed frame has an opaque origin ("null"), so '*' is the only usable target origin.
    // The message carries no secrets: only the outcome of the frame's own submission.
    target.postMessage({ type: P + 'result', ok: ok, message: message || '' }, '*');
    toHost({ type: P + 'embed-result', slug: frame.getAttribute('data-artifactserver-slug') || '', ok: ok, message: message || '' });
  }

  window.addEventListener('message', async function (e) {
    var d = e.data;
    if (!d || typeof d.type !== 'string' || d.type.indexOf(P) !== 0) return;
    // Only accept messages from one of our own form frames.
    var frame = frameFor(e.source);
    if (!frame) return;

    if (d.type === P + 'height') {
      var h = Math.min(Math.max(parseInt(d.height, 10) || 0, 150), 50000);
      frame.style.height = h + 'px';
      return;
    }

    if (d.type === P + 'dirty') { frame.__artifactServerDirty = d.dirty === true; return; }
    if (d.type === P + 'reload') { refreshPage(frame); return; }

    if (d.type !== P + 'submit') return;

    // Schema check: fields must be { string: string[] }. The server validates again.
    var fields = d.fields;
    var valid = fields && typeof fields === 'object' && !Array.isArray(fields) && Object.keys(fields).every(function (k) {
      return Array.isArray(fields[k]) && fields[k].every(function (v) { return typeof v === 'string'; });
    });
    if (!valid) { reply(frame, e.source, false, 'Invalid submission data.'); return; }

    if (frame.getAttribute('data-artifactserver-preview') === 'true') {
      reply(frame, e.source, false, 'Preview: submissions are not stored here. Submitted fields: ' + Object.keys(fields).join(', '));
      return;
    }


    // Chat forms (wwwroot/js/chat.js) name their own target: the answer endpoint of the chat message.
    var slug = frame.getAttribute('data-artifactserver-slug');
    var target = frame.getAttribute('data-artifactserver-submit') || ('api/public/forms/' + encodeURIComponent(slug) + '/submissions');
    frame.__artifactServerSubmitting = true;
    try {
      var res = await fetch(target, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ fields: fields })
      });
      if (res.ok) {
        // Remember the id, so the live update that announces this very submission is not taken for someone else's.
        try { var saved = await res.clone().json(); if (saved && saved.submissionId) ownSubmissions(frame)[saved.submissionId] = true; } catch (_) { }
        reply(frame, e.source, true, '');
        frame.dispatchEvent(new CustomEvent('artifactserver:submitted', { bubbles: true }));
        return;
      }
      var msg = '';
      try {
        var p = await res.json();
        var errors = p.errors ? Object.keys(p.errors).map(function (k) { return [].concat(p.errors[k]).join(' '); }).join(' ') : '';
        msg = errors || p.detail || p.title || '';
      } catch (_) { }
      if (res.status === 429) msg = 'Too many submissions. Please try again in a minute.';
      reply(frame, e.source, false, msg || ('Submission failed (HTTP ' + res.status + ').'));
    } catch (_) {
      reply(frame, e.source, false, 'Network error, submission failed.');
    } finally {
      frame.__artifactServerSubmitting = false;
      var queued = frame.__artifactServerQueued;
      frame.__artifactServerQueued = null;
      if (queued) queued();
    }
  });

  // ---- Live updates of public pages (Components/Shared/PublicFormView.razor, Endpoints/LiveEndpoints.cs) ----
  // The server sends the form's state on connect and after every change: a new version means the definition changed
  // (HTML, title, open state, ...) and the page is loaded again; a new latest id means another respondent saved the
  // shared state, which is handed to the form script (artifactserver:latest). Nothing is reloaded while the user has
  // unsaved input in the form: a banner offers the reload instead.

  function ownSubmissions(frame) { return frame.__artifactServerOwn || (frame.__artifactServerOwn = {}); }

  function liveHost() { return document.querySelector('[data-artifactserver-live]'); }

  function refreshPage(frame) {
    if (frame && frame.__artifactServerDirty) showBanner();
    else location.reload();
  }

  function showBanner() {
    var host = liveHost();
    if (!host || host.querySelector('.live-banner')) return;
    var banner = document.createElement('div');
    banner.className = 'live-banner';
    banner.setAttribute('role', 'status');
    var text = document.createElement('span');
    text.textContent = 'This form was updated by someone else. Reload to see the changes; your unsaved input will be lost.';
    var button = document.createElement('button');
    button.type = 'button';
    button.textContent = 'Reload';
    button.addEventListener('click', function () { location.reload(); });
    banner.appendChild(text);
    banner.appendChild(button);
    host.insertBefore(banner, host.firstChild);
  }

  var live = null; // { host, source, retry }

  function stopLive() {
    if (!live) return;
    if (live.source) live.source.close();
    clearTimeout(live.retry);
    live = null;
  }

  function startLive() {
    var host = liveHost();
    if (live && live.host === host) return;
    stopLive();
    if (!host || typeof EventSource !== 'function') return;
    var state = {
      version: host.getAttribute('data-artifactserver-version') || '',
      latestId: host.getAttribute('data-artifactserver-latest-id') || ''
    };
    var current = live = { host: host, source: null, retry: 0 };

    function apply(s) {
      var frame = host.querySelector('iframe[data-artifactserver-slug]');
      if (!s.exists || s.version !== state.version) { refreshPage(frame); return; }
      var id = s.latestId || '';
      if (id === state.latestId || !frame) return;
      // Wait for this frame's own submit to finish: its answer says whether this update is that submission.
      if (frame.__artifactServerSubmitting) { frame.__artifactServerQueued = function () { apply(s); }; return; }
      state.latestId = id;
      // The frame has an opaque origin, so '*' is the only usable target; the data is what the page already shows.
      frame.contentWindow.postMessage({ type: P + 'latest', latest: s.latest || null, own: !!ownSubmissions(frame)[id] }, '*');
    }

    function connect() {
      if (live !== current) return;
      var slug = host.getAttribute('data-artifactserver-live');
      var source = current.source = new EventSource('api/public/forms/' + encodeURIComponent(slug) + '/events');
      source.addEventListener('state', function (e) {
        var s;
        try { s = JSON.parse(e.data); } catch (_) { return; }
        if (s && typeof s === 'object') apply(s);
      });
      source.addEventListener('error', function () {
        // A dropped connection is retried by EventSource itself; a refused one (404, 503) closes it: try again later.
        if (source.readyState === 2 && live === current) current.retry = setTimeout(connect, 60000);
      });
    }
    connect();
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', startLive);
  else startLive();
  // Blazor enhanced navigation swaps the page content without a load event.
  document.addEventListener('DOMContentLoaded', function () {
    if (window.Blazor && typeof window.Blazor.addEventListener === 'function') window.Blazor.addEventListener('enhancedload', startLive);
  });
})();
