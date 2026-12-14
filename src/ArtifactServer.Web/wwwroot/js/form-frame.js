// Parent-side bridge for sandboxed form iframes (see Components/Shared/FormFrame.razor and
// ArtifactServer.Application.Forms.FormDocumentBuilder for the iframe side).
// Registered once per page load; works across Blazor enhanced navigation because frames are looked up per message.
(function () {
  'use strict';
  if (window.__artifactServerFrameBridge) return;
  window.__artifactServerFrameBridge = true;

  var P = 'artifactserver:';

  function frameFor(source) {
    var frames = document.querySelectorAll('iframe[data-artifactserver-slug]');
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


    var slug = frame.getAttribute('data-artifactserver-slug');
    try {
      var res = await fetch('api/public/forms/' + encodeURIComponent(slug) + '/submissions', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ fields: fields })
      });
      if (res.ok) { reply(frame, e.source, true, ''); return; }
      var msg = '';
      try { var p = await res.json(); msg = p.detail || p.title || ''; } catch (_) { }
      if (res.status === 429) msg = 'Too many submissions. Please try again in a minute.';
      reply(frame, e.source, false, msg || ('Submission failed (HTTP ' + res.status + ').'));
    } catch (_) {
      reply(frame, e.source, false, 'Network error, submission failed.');
    }
  });
})();
