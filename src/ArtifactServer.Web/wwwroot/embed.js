// ArtifactServer form embed loader. Usage on a page of an allowed origin (ArtifactServer:EmbedAllowedOrigins):
//
//   <div data-artifactserver-form="SLUG"></div>
//   <script src="https://ARTIFACTSERVER/embed.js" async></script>
//
// Every element with data-artifactserver-form gets an iframe of /embed/SLUG. The iframe follows the form's height,
// and after each submission the element dispatches a bubbling "artifactserver:submitted" CustomEvent with
// detail { slug, ok, message }. Optional attributes: data-title (iframe title), data-height (initial height in px).
// Elements added later (SPA): call window.ArtifactServerEmbed.scan() or window.ArtifactServerEmbed.mount(element).
(function () {
  'use strict';
  if (window.ArtifactServerEmbed) { window.ArtifactServerEmbed.scan(); return; }

  var P = 'artifactserver:';
  var script = document.currentScript;
  var base = new URL('.', script && script.src ? script.src : location.href);
  var mounted = [];

  function mount(el) {
    if (!el || el.__artifactServerMounted) return;
    var slug = el.getAttribute('data-artifactserver-form');
    if (!slug) return;
    el.__artifactServerMounted = true;
    var frame = document.createElement('iframe');
    frame.src = new URL('embed/' + encodeURIComponent(slug) + '?origin=' + encodeURIComponent(location.origin), base).href;
    frame.title = el.getAttribute('data-title') || 'Form';
    var h = parseInt(el.getAttribute('data-height'), 10);
    frame.style.cssText = 'display:block;width:100%;border:0;height:' + (h > 0 ? h : 600) + 'px';
    el.appendChild(frame);
    mounted.push({ el: el, frame: frame, slug: slug });
  }

  function scan(root) {
    var list = (root || document).querySelectorAll('[data-artifactserver-form]');
    for (var i = 0; i < list.length; i++) mount(list[i]);
  }

  window.addEventListener('message', function (e) {
    if (e.origin !== base.origin) return;
    var d = e.data;
    if (!d || typeof d.type !== 'string' || d.type.indexOf(P + 'embed-') !== 0) return;
    var entry = null;
    for (var i = 0; i < mounted.length; i++) if (mounted[i].frame.contentWindow === e.source) { entry = mounted[i]; break; }
    if (!entry) return;

    if (d.type === P + 'embed-height') {
      var h = Math.min(Math.max(parseInt(d.height, 10) || 0, 50), 50000);
      entry.frame.style.height = h + 'px';
    } else if (d.type === P + 'embed-result') {
      entry.el.dispatchEvent(new CustomEvent(P + 'submitted', {
        bubbles: true,
        detail: { slug: entry.slug, ok: !!d.ok, message: String(d.message || '') }
      }));
    }
  });

  window.ArtifactServerEmbed = { scan: scan, mount: mount };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', function () { scan(); });
  else scan();
})();
