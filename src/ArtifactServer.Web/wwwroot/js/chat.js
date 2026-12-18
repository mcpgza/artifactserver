// Human side of a chat (Components/Pages/ChatPage.razor). Loads messages from /api/public/chats/{token}/messages,
// follows /api/public/chats/{token}/events (server-sent "state" events with the last message number) and sends text,
// files, choice answers and form answers. Agent text arrives as sanitized HTML (server side); human text is always
// inserted as text. Embedded forms run in sandboxed frames; wwwroot/js/form-frame.js posts their answers.
(function () {
  'use strict';
  if (window.__artifactServerChat) return;
  window.__artifactServerChat = true;

  var chat = null; // current page state

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined && text !== null) e.textContent = text;
    return e;
  }

  function formatSize(n) {
    if (n < 1024) return n + ' B';
    if (n < 1024 * 1024) return (n / 1024).toFixed(1) + ' KB';
    return (n / 1024 / 1024).toFixed(1) + ' MB';
  }

  function formatTime(iso) {
    var d = new Date(iso);
    return isNaN(d) ? '' : d.toLocaleString(undefined, { dateStyle: 'short', timeStyle: 'short' });
  }

  async function problemText(res) {
    try {
      var p = await res.json();
      if (p.errors) return Object.keys(p.errors).map(function (k) { return [].concat(p.errors[k]).join(' '); }).join(' ');
      return p.detail || p.title || ('HTTP ' + res.status);
    } catch (_) {
      if (res.status === 413) return 'The message or file is too large.';
      if (res.status === 429) return 'Too many messages. Please wait a minute.';
      return 'HTTP ' + res.status;
    }
  }

  function start() {
    var root = document.querySelector('[data-artifactserver-chat]');
    if (chat && chat.root === root) return;
    stop();
    if (!root) return;
    var token = root.getAttribute('data-artifactserver-chat');
    chat = {
      root: root,
      base: 'api/public/chats/' + encodeURIComponent(token),
      log: root.querySelector('.chat-log'),
      form: root.querySelector('.chat-composer'),
      last: 0,
      loading: null,
      reloadAgain: false,
      questions: {}, // id -> { message, element }
      answers: {},   // question id -> answer message
      source: null,
      retry: 0,
      ended: false
    };
    wireComposer(chat);
    load(chat).then(function () { connect(chat); });
  }

  function stop() {
    if (!chat) return;
    if (chat.source) chat.source.close();
    clearTimeout(chat.retry);
    chat = null;
  }

  // ---- Loading and live updates ----

  function load(c) {
    if (c.loading) { c.reloadAgain = true; return c.loading; }
    c.loading = (async function () {
      try {
        while (true) {
          var res = await fetch(c.base + '/messages?after=' + c.last + '&limit=200', { cache: 'no-store' });
          if (res.status === 404) { end(c); return; }
          if (!res.ok) return;
          var page = await res.json();
          render(c, page.messages || []);
          c.last = Math.max(c.last, page.lastNumber || 0);
          if (!page.hasMore) break;
        }
      } catch (_) { /* network: the next state event or reconnect loads again */ }
      finally {
        c.loading = null;
        var empty = c.log.querySelector('.chat-empty');
        if (empty) {
          if (c.log.querySelector('.chat-msg')) empty.remove();
          else empty.textContent = 'No messages yet.';
        }
        if (c.reloadAgain) { c.reloadAgain = false; load(c); }
      }
    })();
    return c.loading;
  }

  function connect(c) {
    if (chat !== c || c.ended || typeof EventSource !== 'function') return;
    var source = c.source = new EventSource(c.base + '/events');
    source.addEventListener('state', function (e) {
      var s;
      try { s = JSON.parse(e.data); } catch (_) { return; }
      if (!s || typeof s !== 'object') return;
      if (!s.exists) { end(c); return; }
      if ((s.lastNumber || 0) > c.last) load(c);
    });
    source.addEventListener('error', function () {
      // A dropped connection is retried by EventSource itself; a refused one (404, 503) closes it: try again later.
      if (source.readyState === 2 && chat === c && !c.ended) {
        c.retry = setTimeout(function () { load(c).then(function () { connect(c); }); }, 30000);
      }
    });
  }

  function end(c) {
    c.ended = true;
    if (c.source) c.source.close();
    var banner = c.root.querySelector('.chat-ended');
    if (banner) banner.hidden = false;
    c.form.hidden = true;
    c.root.querySelectorAll('.chat-choice button, .chat-choice input').forEach(function (b) { b.disabled = true; });
  }

  // ---- Rendering ----

  function nearBottom() {
    return window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 120;
  }

  function render(c, messages) {
    if (!messages.length) return;
    var stick = nearBottom();
    messages.forEach(function (m) {
      if (c.log.querySelector('[data-id="' + m.id + '"]')) return;
      c.log.appendChild(renderMessage(c, m));
      if (m.kind === 'answer' && m.replyToId) markAnswered(c, m.replyToId, m);
    });
    if (stick) window.scrollTo(0, document.documentElement.scrollHeight);
  }

  function renderMessage(c, m) {
    var item = el('article', 'chat-msg chat-' + m.author);
    item.setAttribute('data-id', m.id);
    var meta = el('div', 'chat-meta', (m.author === 'agent' ? 'Agent' : 'You') + ' · ' + formatTime(m.createdAt));
    item.appendChild(meta);
    var bubble = el('div', 'chat-bubble');
    item.appendChild(bubble);

    if (m.kind === 'answer') {
      bubble.appendChild(renderAnswer(c, m));
    } else if (m.author === 'agent' && m.html) {
      var body = el('div', 'chat-text md');
      body.innerHTML = m.html; // sanitized on the server (ChatMarkdownRenderer)
      bubble.appendChild(body);
    } else if (m.text) {
      bubble.appendChild(el('div', 'chat-text plain', m.text));
    }

    if (m.kind === 'choice') bubble.appendChild(renderChoice(c, m));
    if (m.kind === 'form') bubble.appendChild(renderForm(c, m));

    if (m.attachments && m.attachments.length) {
      var files = el('ul', 'chat-attachments');
      m.attachments.forEach(function (a) {
        var li = el('li');
        var link = el('a', null, a.fileName);
        link.href = c.base + '/files/' + a.id;
        link.setAttribute('download', a.fileName);
        link.rel = 'noreferrer';
        li.appendChild(link);
        li.appendChild(el('span', 'muted', ' (' + formatSize(a.size) + ')'));
        files.appendChild(li);
      });
      bubble.appendChild(files);
    }

    if (m.kind === 'choice' || m.kind === 'form') {
      c.questions[m.id] = { message: m, element: item };
      if (m.answered && !c.answers[m.id]) item.classList.add('answered');
      var pending = c.answers[m.id];
      if (pending) applyAnswer(c, c.questions[m.id], pending);
    }
    return item;
  }

  function renderChoice(c, m) {
    var box = el('div', 'chat-choice');
    var choices = m.choices || [];
    if (m.multiple) {
      choices.forEach(function (ch) {
        var label = el('label', 'check');
        var input = el('input');
        input.type = 'checkbox';
        input.value = ch.value;
        input.disabled = !!m.answered;
        label.appendChild(input);
        label.appendChild(document.createTextNode(ch.label));
        box.appendChild(label);
      });
      var send = el('button', 'primary', 'Submit');
      send.type = 'button';
      send.disabled = !!m.answered;
      send.addEventListener('click', function () {
        var picked = Array.prototype.filter.call(box.querySelectorAll('input[type=checkbox]'), function (i) { return i.checked; })
          .map(function (i) { return i.value; });
        if (!picked.length) { showError(c, 'Pick at least one option.'); return; }
        answer(c, m.id, { choice: picked }, box);
      });
      box.appendChild(send);
    } else {
      choices.forEach(function (ch) {
        var b = el('button', 'chat-option', ch.label);
        b.type = 'button';
        b.setAttribute('data-value', ch.value);
        b.disabled = !!m.answered;
        b.addEventListener('click', function () { answer(c, m.id, { choice: [ch.value] }, box); });
        box.appendChild(b);
      });
    }
    return box;
  }

  function renderForm(c, m) {
    var box = el('div', 'chat-form');
    if (m.answered) {
      box.appendChild(el('p', 'muted', 'Form submitted.'));
      return box;
    }
    var frame = document.createElement('iframe');
    frame.className = 'form-frame chat-form-frame';
    frame.title = 'Form';
    // No allow-same-origin: the form runs in an opaque origin and cannot touch this page or the chat link.
    frame.setAttribute('sandbox', 'allow-scripts allow-forms allow-popups allow-modals');
    frame.setAttribute('referrerpolicy', 'no-referrer');
    frame.setAttribute('data-artifactserver-submit', c.base + '/messages/' + m.id + '/answer');
    frame.srcdoc = m.formDocument || '';
    frame.addEventListener('artifactserver:submitted', function () { load(c); });
    box.appendChild(frame);
    return box;
  }

  function renderAnswer(c, m) {
    var q = c.questions[m.replyToId];
    var values = m.values || {};
    if (q && q.message.kind === 'choice') {
      var labels = (values.choice || []).map(function (v) {
        var match = (q.message.choices || []).filter(function (ch) { return ch.value === v; })[0];
        return match ? match.label : v;
      });
      return el('div', 'chat-text plain', labels.join(', '));
    }
    var list = el('dl', 'chat-values');
    Object.keys(values).forEach(function (k) {
      list.appendChild(el('dt', null, k));
      list.appendChild(el('dd', null, (values[k] || []).join(', ')));
    });
    return list;
  }

  function markAnswered(c, questionId, answerMessage) {
    c.answers[questionId] = answerMessage;
    var q = c.questions[questionId];
    if (q) applyAnswer(c, q, answerMessage);
  }

  function applyAnswer(c, q, a) {
    q.element.classList.add('answered');
    var picked = (a.values && a.values.choice) || [];
    q.element.querySelectorAll('.chat-choice button, .chat-choice input').forEach(function (b) {
      b.disabled = true;
      var v = b.getAttribute('data-value') || b.value;
      if (picked.indexOf(v) >= 0) { b.classList.add('picked'); if (b.type === 'checkbox') b.checked = true; }
    });
    var frame = q.element.querySelector('.chat-form-frame');
    if (frame) {
      var note = el('p', 'muted', 'Form submitted.');
      frame.replaceWith(note);
    }
  }

  // ---- Sending ----

  async function answer(c, id, fields, box) {
    box.querySelectorAll('button, input').forEach(function (b) { b.disabled = true; });
    try {
      var res = await fetch(c.base + '/messages/' + id + '/answer', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ fields: fields })
      });
      if (!res.ok) {
        showError(c, await problemText(res));
        if (res.status !== 400 && res.status !== 404) box.querySelectorAll('button, input').forEach(function (b) { b.disabled = false; });
        return;
      }
      hideError(c);
      load(c);
    } catch (_) {
      showError(c, 'Network error, the answer was not sent.');
      box.querySelectorAll('button, input').forEach(function (b) { b.disabled = false; });
    }
  }

  function wireComposer(c) {
    var form = c.form;
    var text = form.querySelector('textarea');
    var file = form.querySelector('input[type=file]');
    var list = form.querySelector('.chat-files');
    var selected = [];

    function showFiles() {
      list.textContent = '';
      selected.forEach(function (f, i) {
        var chip = el('span', 'chat-file-chip', f.name + ' (' + formatSize(f.size) + ') ');
        var x = el('button', 'link', 'remove');
        x.type = 'button';
        x.addEventListener('click', function () { selected.splice(i, 1); showFiles(); });
        chip.appendChild(x);
        list.appendChild(chip);
      });
    }

    file.addEventListener('change', function () {
      Array.prototype.forEach.call(file.files, function (f) { selected.push(f); });
      file.value = '';
      showFiles();
    });

    text.addEventListener('keydown', function (e) {
      if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); form.requestSubmit(); }
    });

    form.addEventListener('submit', async function (e) {
      e.preventDefault();
      var value = text.value.trim();
      if (!value && !selected.length) return;
      var button = form.querySelector('button[type=submit]');
      button.disabled = true;
      try {
        var res;
        if (selected.length) {
          var data = new FormData();
          data.append('text', value);
          selected.forEach(function (f) { data.append('file', f, f.name); });
          res = await fetch(c.base + '/messages', { method: 'POST', body: data });
        } else {
          res = await fetch(c.base + '/messages', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ text: value })
          });
        }
        if (!res.ok) { showError(c, await problemText(res)); return; }
        hideError(c);
        text.value = '';
        selected = [];
        showFiles();
        await load(c);
        window.scrollTo(0, document.documentElement.scrollHeight);
      } catch (_) {
        showError(c, 'Network error, the message was not sent.');
      } finally {
        button.disabled = false;
        text.focus();
      }
    });
  }

  function showError(c, message) {
    var box = c.root.querySelector('.chat-error');
    box.textContent = message;
    box.hidden = false;
  }

  function hideError(c) {
    var box = c.root.querySelector('.chat-error');
    box.hidden = true;
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start);
  else start();
  // Blazor enhanced navigation swaps the page content without a load event.
  document.addEventListener('DOMContentLoaded', function () {
    if (window.Blazor && typeof window.Blazor.addEventListener === 'function') window.Blazor.addEventListener('enhancedload', start);
  });
})();
