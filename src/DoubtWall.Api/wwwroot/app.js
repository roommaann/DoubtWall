const state = {
  token: localStorage.getItem('dw_token') || '',
  user: JSON.parse(localStorage.getItem('dw_user') || 'null'),
  sessions: [],
  currentSessionId: Number(localStorage.getItem('dw_session_id') || 0),
  doubts: [],
  filter: 'all',
  search: '',
  pendingDuplicateQuestion: '',
  pendingDuplicateId: 0,
  answeringDoubtId: 0,
  isRegisterMode: false,
  hub: null,
  joinedHubSessionId: 0,
  deferredInstallPrompt: null,
  recentChangedIds: new Set()
};

const OFFLINE_SESSIONS_KEY = 'dw_offline_sessions';
const OFFLINE_DOUBTS_PREFIX = 'dw_offline_doubts_';

const $ = (id) => document.getElementById(id);

function showToast(msg, ms = 3200) {
  const el = $('toast');
  el.textContent = msg;
  el.classList.remove('hidden');
  clearTimeout(showToast._t);
  showToast._t = setTimeout(() => el.classList.add('hidden'), ms);
}

function escapeHtml(str) {
  if (!str) return '';
  return String(str)
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

function formatTime(iso) {
  if (!iso) return '';
  const d = new Date(iso);
  return d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
}

function isTeacherOrAdmin() {
  return state.user && (state.user.role === 'Teacher' || state.user.role === 'Admin');
}

function saveOfflineSessions(sessions) {
  try {
    localStorage.setItem(OFFLINE_SESSIONS_KEY, JSON.stringify(sessions));
  } catch { /* ignore quota */ }
}

function loadOfflineSessions() {
  try {
    return JSON.parse(localStorage.getItem(OFFLINE_SESSIONS_KEY) || '[]');
  } catch {
    return [];
  }
}

function saveOfflineDoubts(sessionId, doubts) {
  try {
    localStorage.setItem(`${OFFLINE_DOUBTS_PREFIX}${sessionId}`, JSON.stringify(doubts));
  } catch { /* ignore quota */ }
}

function loadOfflineDoubts(sessionId) {
  try {
    return JSON.parse(localStorage.getItem(`${OFFLINE_DOUBTS_PREFIX}${sessionId}`) || '[]');
  } catch {
    return [];
  }
}

async function apiFetch(url, options = {}) {
  const headers = { ...(options.headers || {}) };
  if (state.token) {
    headers['Authorization'] = `Bearer ${state.token}`;
  }
  if (options.body && !(options.body instanceof FormData)) {
    headers['Content-Type'] = 'application/json';
  }

  const res = await fetch(url, { ...options, headers });
  if (res.status === 401 && state.token) {
    logout();
    throw new Error('Session expired. Please sign in again.');
  }
  const text = await res.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  return { ok: res.ok, status: res.status, data };
}

function updateOnlineUi() {
  const offline = !navigator.onLine;
  $('offline-banner').classList.toggle('hidden', !offline);
  if (offline) {
    $('connection-dot').className = 'dot offline';
    $('connection-text').textContent = 'Offline';
  }
}

// PWA registration & install prompt
if ('serviceWorker' in navigator) {
  navigator.serviceWorker.register('/sw.js').catch(() => {});
}

window.addEventListener('beforeinstallprompt', (e) => {
  e.preventDefault();
  state.deferredInstallPrompt = e;
  $('install-pwa-btn').classList.remove('hidden');
});

$('install-pwa-btn').addEventListener('click', async () => {
  if (!state.deferredInstallPrompt) return;
  state.deferredInstallPrompt.prompt();
  await state.deferredInstallPrompt.userChoice;
  state.deferredInstallPrompt = null;
  $('install-pwa-btn').classList.add('hidden');
});

window.addEventListener('online', () => {
  updateOnlineUi();
  if (state.token) {
    loadSessions().then(() => loadDoubts());
    connectSignalR();
  }
});

window.addEventListener('offline', updateOnlineUi);

// Auth Screen
function setAuthMode(register) {
  state.isRegisterMode = register;
  $('tab-login')?.classList.toggle('btn-primary', !register);
  $('tab-register').textContent = register ? 'Back to Sign In' : 'Create Student Account';
  $('tab-register').classList.toggle('btn-primary', false);
  $('register-name-group').classList.toggle('hidden', !register);
  $('auth-submit-btn').textContent = register ? 'Create Student Account' : 'Sign In';
  $('auth-error').classList.add('hidden');
}

$('tab-login')?.addEventListener('click', () => setAuthMode(false));
$('tab-register').addEventListener('click', () => setAuthMode(!state.isRegisterMode));

document.querySelectorAll('[data-demo]').forEach((btn) => {
  btn.addEventListener('click', () => {
    const [u, p] = btn.dataset.demo.split(':');
    setAuthMode(false);
    $('auth-username').value = u;
    $('auth-password').value = p;
    $('auth-form').requestSubmit();
  });
});

$('auth-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  $('auth-error').classList.add('hidden');
  const username = $('auth-username').value.trim();
  const password = $('auth-password').value;
  const displayName = $('auth-displayname').value.trim();

  const endpoint = state.isRegisterMode ? '/api/auth/register' : '/api/auth/login';
  const payload = state.isRegisterMode
    ? { username, displayName, password }
    : { username, password };

  try {
    const res = await apiFetch(endpoint, { method: 'POST', body: JSON.stringify(payload) });
    if (!res.ok) {
      $('auth-error').textContent = res.data?.message || 'Authentication failed.';
      $('auth-error').classList.remove('hidden');
      return;
    }

    state.token = res.data.token;
    state.user = res.data.user;
    localStorage.setItem('dw_token', state.token);
    localStorage.setItem('dw_user', JSON.stringify(state.user));
    await enterApp();
  } catch (err) {
    $('auth-error').textContent = err.message || 'Network error.';
    $('auth-error').classList.remove('hidden');
  }
});

function logout() {
  state.token = '';
  state.user = null;
  localStorage.removeItem('dw_token');
  localStorage.removeItem('dw_user');
  if (state.hub) {
    state.hub.stop().catch(() => {});
    state.hub = null;
  }
  $('app-shell').classList.add('hidden');
  $('auth-screen').classList.remove('hidden');
}

$('logout-btn').addEventListener('click', logout);

$('teacher-new-session-btn')?.addEventListener('click', () => $('new-session-btn').click());
$('teacher-outline-btn')?.addEventListener('click', () => $('outline-modal-btn').click());
$('teacher-projector-btn')?.addEventListener('click', () => $('projector-btn').click());
$('teacher-dashboard-btn')?.addEventListener('click', () => $('nav-dashboard').click());

async function enterApp() {
  $('auth-screen').classList.add('hidden');
  $('app-shell').classList.remove('hidden');

  const displayName = state.user.displayName === 'Prof. Ada Lovelace' ? 'Instructor' : state.user.displayName;
  $('user-badge').textContent = `${displayName} (${state.user.role})`;

  const teacher = isTeacherOrAdmin();
  $('nav-dashboard').classList.toggle('hidden', !teacher);
  $('outline-modal-btn').classList.add('hidden');
  $('new-session-btn').classList.add('hidden');
  $('projector-btn').classList.toggle('hidden', teacher);
  $('join-code-input').classList.toggle('hidden', teacher);
  $('join-code-btn').classList.toggle('hidden', teacher);
  $('toggle-session-btn').classList.toggle('hidden', !teacher);
  $('ask-doubt-card').classList.toggle('hidden', teacher);
  $('teacher-panel-card').classList.toggle('hidden', !teacher);
  const isAdmin = state.user.role === 'Admin';
  $('nav-wall').classList.toggle('hidden', isAdmin);
  $('nav-users').classList.toggle('hidden', !isAdmin);

  updateOnlineUi();
  loadHealthInfo();
  await loadSessions();
  await loadDoubts();
  await connectSignalR();

  if (isAdmin) {
    $('nav-dashboard').click();
  }
}

async function loadHealthInfo() {
  try {
    const res = await fetch('/health');
    if (!res.ok) return;
    const data = await res.json();
    const badge = $('db-provider-badge');
    const isSupabase = (data.databaseProvider || '').includes('Supabase');
    badge.textContent = `DB: ${data.databaseProvider || 'SQLite'}`;
    badge.className = `badge ${isSupabase ? 'badge-green' : 'badge-muted'}`;
    const aiBadge = $('ai-provider-badge');
    if (aiBadge && data.aiProvider) {
      aiBadge.textContent = data.aiProvider;
    }
  } catch { /* ignore when offline */ }
}

// Navigation
document.querySelectorAll('.nav-tab').forEach((tab) => {
  tab.addEventListener('click', async () => {
    document.querySelectorAll('.nav-tab').forEach((t) => t.classList.remove('active'));
    tab.classList.add('active');
    const view = tab.dataset.view;
    $('view-wall').classList.toggle('hidden', view !== 'wall');
    $('view-dashboard').classList.toggle('hidden', view !== 'dashboard');
    $('view-users').classList.toggle('hidden', view !== 'users');

    if (view === 'dashboard') {
      await loadDashboard();
    } else if (view === 'users') {
      await loadUsers();
    }
  });
});

// SignalR
async function connectSignalR() {
  if (!navigator.onLine || typeof signalR === 'undefined') return;
  if (state.hub) {
    try { await state.hub.stop(); } catch {}
  }

  const connection = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/doubts', { accessTokenFactory: () => state.token })
    .withAutomaticReconnect()
    .build();

  connection.on('RankingUpdated', async (sessionId) => {
    if (sessionId === state.currentSessionId) {
      await loadDoubts();
    }
  });

  connection.on('DoubtCreated', (dto) => {
    if (dto?.id) markPulse(dto.id);
  });

  connection.on('DoubtUpvoted', (dto) => {
    if (dto?.id) markPulse(dto.id);
  });

  connection.on('DashboardUpdated', async () => {
    if (!$('view-dashboard').classList.contains('hidden')) {
      await loadDashboard();
    }
  });

  connection.onreconnected(async () => {
    $('connection-dot').className = 'dot live';
    $('connection-text').textContent = 'Live';
    await joinHubGroups();
    await loadDoubts();
  });

  connection.onclose(() => {
    $('connection-dot').className = 'dot offline';
    $('connection-text').textContent = navigator.onLine ? 'Reconnecting' : 'Offline';
  });

  try {
    await connection.start();
    state.hub = connection;
    $('connection-dot').className = 'dot live';
    $('connection-text').textContent = 'Live';
    await joinHubGroups();
  } catch {
    $('connection-dot').className = 'dot offline';
    $('connection-text').textContent = 'Offline';
  }
}

async function joinHubGroups() {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  if (state.joinedHubSessionId && state.joinedHubSessionId !== state.currentSessionId) {
    await state.hub.invoke('LeaveSession', state.joinedHubSessionId).catch(() => {});
  }
  if (state.currentSessionId) {
    await state.hub.invoke('JoinSession', state.currentSessionId).catch(() => {});
    state.joinedHubSessionId = state.currentSessionId;
  }
  if (isTeacherOrAdmin()) {
    await state.hub.invoke('JoinDashboard').catch(() => {});
  }
}

function markPulse(doubtId) {
  state.recentChangedIds.add(doubtId);
  setTimeout(() => state.recentChangedIds.delete(doubtId), 2000);
}

function getJoinedSessionIds() {
  try {
    const raw = localStorage.getItem('dw_joined_sessions');
    return raw ? JSON.parse(raw) : [];
  } catch {
    return [];
  }
}

function addJoinedSessionId(id) {
  const ids = getJoinedSessionIds();
  if (!ids.includes(id)) {
    ids.push(id);
    localStorage.setItem('dw_joined_sessions', JSON.stringify(ids));
  }
}

// Sessions
async function loadSessions() {
  try {
    const res = await apiFetch('/api/sessions');
    if (res.ok && Array.isArray(res.data)) {
      state.sessions = res.data;
      saveOfflineSessions(res.data);
    }
  } catch {
    state.sessions = loadOfflineSessions();
  }

  if (!state.sessions.length) {
    state.sessions = loadOfflineSessions();
  }

  renderSessionSelect();

  if (isTeacherOrAdmin()) {
    if (!state.currentSessionId || !state.sessions.some((s) => s.id === state.currentSessionId)) {
      const active = state.sessions.find((s) => s.isActive) || state.sessions[0];
      state.currentSessionId = active ? active.id : 0;
    }
  } else {
    const joinedIds = getJoinedSessionIds();
    if (!state.currentSessionId || !joinedIds.includes(state.currentSessionId)) {
      state.currentSessionId = joinedIds.find((id) => state.sessions.some((s) => s.id === id)) || 0;
    }
  }

  if (state.currentSessionId) {
    $('session-select').value = String(state.currentSessionId);
    localStorage.setItem('dw_session_id', String(state.currentSessionId));
  } else {
    $('session-select').value = '';
    localStorage.removeItem('dw_session_id');
  }
  renderCurrentSessionMeta();
}

function renderSessionSelect() {
  const sel = $('session-select');
  const visibleSessions = isTeacherOrAdmin()
    ? state.sessions
    : state.sessions.filter((s) => getJoinedSessionIds().includes(s.id));

  if (!visibleSessions.length) {
    sel.innerHTML = `<option value="">Enter class code to join...</option>`;
  } else {
    sel.innerHTML = visibleSessions.map((s) => {
      const tag = s.isActive ? 'LIVE' : 'PAST';
      return `<option value="${s.id}">[${tag}] ${escapeHtml(s.title)} (${escapeHtml(s.joinCode)})</option>`;
    }).join('');
  }

  const dashSel = $('dash-session-filter');
  const prevDash = dashSel.value;
  dashSel.innerHTML = `<option value="">All Sessions</option>` +
    state.sessions.map((s) => `<option value="${s.id}">${escapeHtml(s.title)}</option>`).join('');
  dashSel.value = prevDash;
}

function getCurrentSession() {
  return state.sessions.find((s) => s.id === state.currentSessionId) || null;
}

function renderCurrentSessionMeta() {
  const s = getCurrentSession();
  if (!s) {
    $('outline-preview').textContent = 'No session selected.';
    $('outline-code-pill').textContent = '';
    return;
  }
  $('session-status-badge').textContent = s.isActive ? 'Active' : 'Closed (Offline Ready)';
  $('session-status-badge').className = `badge ${s.isActive ? 'badge-green' : 'badge-muted'}`;
  $('toggle-session-btn').textContent = s.isActive ? 'Close Session' : 'Reopen Session';
  $('outline-code-pill').textContent = s.joinCode;
  $('outline-preview').textContent = s.courseOutlineText || 'No course outline text uploaded yet.';
}

$('session-select').addEventListener('change', async (e) => {
  state.currentSessionId = Number(e.target.value);
  localStorage.setItem('dw_session_id', String(state.currentSessionId));
  renderCurrentSessionMeta();
  $('ask-ai-result').classList.add('hidden');
  await joinHubGroups();
  await loadDoubts();
});

$('join-code-btn').addEventListener('click', async () => {
  const code = $('join-code-input').value.trim();
  if (!code) return;
  try {
    const res = await apiFetch(`/api/sessions/join/${encodeURIComponent(code)}`);
    if (!res.ok) {
      showToast(res.data?.message || 'Session code not found.');
      return;
    }
    addJoinedSessionId(res.data.id);
    if (!state.sessions.some((s) => s.id === res.data.id)) {
      state.sessions.unshift(res.data);
    }
    renderSessionSelect();
    state.currentSessionId = res.data.id;
    $('session-select').value = String(res.data.id);
    localStorage.setItem('dw_session_id', String(res.data.id));
    renderCurrentSessionMeta();
    await joinHubGroups();
    await loadDoubts();
    showToast(`Joined ${res.data.title}`);
  } catch {
    showToast('Unable to join session while offline.');
  }
});

// Doubts
async function loadDoubts() {
  if (!state.currentSessionId) {
    state.doubts = [];
    renderDoubts();
    return;
  }

  const params = new URLSearchParams();
  if (state.filter !== 'all') params.set('filter', state.filter);
  if (state.search.trim()) params.set('search', state.search.trim());

  try {
    const res = await apiFetch(`/api/sessions/${state.currentSessionId}/doubts?${params}`);
    if (res.ok && Array.isArray(res.data)) {
      state.doubts = res.data;
      if (state.filter === 'all' && !state.search.trim()) {
        saveOfflineDoubts(state.currentSessionId, res.data);
      }
      renderDoubts();
      return;
    }
  } catch { /* fallback offline */ }

  let offlineDoubts = loadOfflineDoubts(state.currentSessionId);
  if (state.filter === 'unanswered') offlineDoubts = offlineDoubts.filter((d) => !d.isAnswered);
  if (state.filter === 'answered') offlineDoubts = offlineDoubts.filter((d) => d.isAnswered);
  if (state.search.trim()) {
    const q = state.search.trim().toLowerCase();
    offlineDoubts = offlineDoubts.filter((d) =>
      d.questionText.toLowerCase().includes(q) ||
      (d.aiAnswer || '').toLowerCase().includes(q) ||
      (d.teacherAnswer || '').toLowerCase().includes(q)
    );
  }
  state.doubts = offlineDoubts;
  renderDoubts();
}

function renderDoubts() {
  const container = $('doubts-list');
  if (!state.doubts.length) {
    container.innerHTML = `<div class="card muted" style="text-align:center;">No doubts match this filter yet. Be the first to ask!</div>`;
    return;
  }

  const teacher = isTeacherOrAdmin();
  container.innerHTML = state.doubts.map((d) => {
    const pulseClass = state.recentChangedIds.has(d.id) ? 'pulse' : '';
    const answeredClass = d.isAnswered ? 'answered' : '';
    const votedClass = d.hasUpvoted ? 'voted' : '';

    return `
      <article class="doubt-card ${answeredClass} ${pulseClass}">
        <button class="upvote-btn ${votedClass}" data-upvote="${d.id}" title="${d.hasUpvoted ? 'Already upvoted' : 'Upvote this doubt'}">
          <span>▲</span>
          <span class="upvote-count">${d.upvoteCount}</span>
        </button>
        <div>
          <div class="row-between">
            <div class="row">
              <span class="badge ${d.isAnswered ? 'badge-green' : 'badge-amber'}">${d.isAnswered ? 'Answered' : 'Open'}</span>
              ${d.aiAnswer ? '<span class="badge badge-cyan">AI Answered</span>' : ''}
              ${d.isMine ? '<span class="badge badge-muted">Your question</span>' : ''}
            </div>
            <span class="muted">${formatTime(d.createdAt)}</span>
          </div>

          <div class="doubt-question">${escapeHtml(d.questionText)}</div>

          ${d.aiAnswer ? `
            <div class="answer-box">
              <div class="answer-label">AI Course-Outline Answer</div>
              <div>${escapeHtml(d.aiAnswer)}</div>
            </div>` : ''}

          ${d.teacherAnswer ? `
            <div class="answer-box teacher">
              <div class="answer-label">Teacher Answer</div>
              <div>${escapeHtml(d.teacherAnswer)}</div>
            </div>` : ''}

          <div class="row" style="margin-top:0.6rem;">
            <button class="btn btn-sm" data-rerun-ai="${d.id}" type="button">Ask AI on this</button>
            ${teacher ? `
              <button class="btn btn-sm btn-success" data-open-answer="${d.id}" type="button">${d.isAnswered ? 'Edit Answer' : 'Answer / Resolve'}</button>
              ${d.isAnswered ? `<button class="btn btn-sm" data-reopen="${d.id}" type="button">Reopen</button>` : ''}
            ` : ''}
          </div>
        </div>
      </article>`;
  }).join('');
}

$('doubts-list').addEventListener('click', async (e) => {
  const upvoteBtn = e.target.closest('[data-upvote]');
  if (upvoteBtn) {
    const id = Number(upvoteBtn.dataset.upvote);
    await upvoteDoubt(id);
    return;
  }

  const aiBtn = e.target.closest('[data-rerun-ai]');
  if (aiBtn) {
    const id = Number(aiBtn.dataset.rerunAi);
    const res = await apiFetch(`/api/doubts/${id}/ask-ai`, { method: 'POST' });
    if (res.ok) {
      showToast('AI answer refreshed from course outline.');
      await loadDoubts();
    } else {
      showToast(res.data?.message || 'Failed to run AI.');
    }
    return;
  }

  const answerBtn = e.target.closest('[data-open-answer]');
  if (answerBtn) {
    const id = Number(answerBtn.dataset.openAnswer);
    const doubt = state.doubts.find((d) => d.id === id);
    if (!doubt) return;
    state.answeringDoubtId = id;
    $('answer-modal-question').textContent = doubt.questionText;
    $('answer-modal-text').value = doubt.teacherAnswer || '';
    $('answer-modal').classList.remove('hidden');
    return;
  }

  const reopenBtn = e.target.closest('[data-reopen]');
  if (reopenBtn) {
    const id = Number(reopenBtn.dataset.reopen);
    const res = await apiFetch(`/api/doubts/${id}/answer`, {
      method: 'POST',
      body: JSON.stringify({ teacherAnswer: null, markAnswered: false })
    });
    if (res.ok) {
      showToast('Doubt reopened.');
      await loadDoubts();
    }
  }
});

async function upvoteDoubt(id) {
  try {
    const res = await apiFetch(`/api/doubts/${id}/upvote`, { method: 'POST' });
    if (res.status === 409) {
      showToast('Upvote-once rule: you already upvoted this doubt.');
      return;
    }
    if (res.ok) {
      markPulse(id);
      await loadDoubts();
    }
  } catch {
    showToast('Cannot upvote while offline.');
  }
}

// Filters & Search
document.querySelectorAll('.filter-btn').forEach((btn) => {
  btn.addEventListener('click', () => {
    document.querySelectorAll('.filter-btn').forEach((b) => b.classList.remove('btn-primary'));
    btn.classList.add('btn-primary');
    state.filter = btn.dataset.filter;
    loadDoubts();
  });
});

$('doubt-search').addEventListener('input', (e) => {
  state.search = e.target.value;
  loadDoubts();
});

$('projector-btn').addEventListener('click', () => {
  document.body.classList.toggle('projector-mode');
  const active = document.body.classList.contains('projector-mode');
  $('projector-btn').classList.toggle('btn-primary', active);
  $('projector-btn').textContent = active ? 'Exit Projector' : 'Projector Mode';
});

// Post Doubt + Duplicate handling
$('ask-doubt-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  const q = $('doubt-input').value.trim();
  if (q.length < 4) {
    showToast('Please enter at least 4 characters.');
    return;
  }
  await submitDoubt(q, false);
});

async function submitDoubt(questionText, forceCreate) {
  try {
    const res = await apiFetch(`/api/sessions/${state.currentSessionId}/doubts`, {
      method: 'POST',
      body: JSON.stringify({ questionText, forceCreate })
    });

    if (res.status === 409 && res.data?.duplicateOf) {
      state.pendingDuplicateQuestion = questionText;
      state.pendingDuplicateId = res.data.duplicateOf.id;
      $('duplicate-preview').textContent = `"${res.data.duplicateOf.questionText}" (${res.data.duplicateOf.upvoteCount} upvotes)`;
      $('duplicate-box').classList.remove('hidden');
      return;
    }

    if (!res.ok) {
      showToast(res.data?.message || 'Could not post doubt.');
      return;
    }

    $('doubt-input').value = '';
    $('duplicate-box').classList.add('hidden');
    markPulse(res.data.id);
    await loadDoubts();
    showToast('Doubt posted! AI is checking the course outline...');
    setTimeout(() => loadDoubts(), 900);
  } catch {
    showToast('Cannot post a new doubt while offline.');
  }
}

$('upvote-duplicate-btn').addEventListener('click', async () => {
  if (state.pendingDuplicateId) {
    await upvoteDoubt(state.pendingDuplicateId);
  }
  $('duplicate-box').classList.add('hidden');
  $('doubt-input').value = '';
});

$('force-create-btn').addEventListener('click', async () => {
  if (state.pendingDuplicateQuestion) {
    await submitDoubt(state.pendingDuplicateQuestion, true);
  }
});

$('dismiss-duplicate-btn').addEventListener('click', () => {
  $('duplicate-box').classList.add('hidden');
});

// Ask AI box
$('ask-ai-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  const q = $('ask-ai-input').value.trim();
  if (!q) return;

  const box = $('ask-ai-result');
  box.classList.remove('hidden');
  box.innerHTML = `<div class="answer-box">Searching course outline &amp; past doubts...</div>`;

  try {
    const res = await apiFetch(`/api/sessions/${state.currentSessionId}/ask-ai`, {
      method: 'POST',
      body: JSON.stringify({ questionText: q })
    });
    if (!res.ok) {
      box.innerHTML = `<div class="error-text">${escapeHtml(res.data?.message || 'AI error')}</div>`;
      return;
    }
    const d = res.data;
    box.innerHTML = `
      <div class="answer-box">
        <div class="answer-label">Semantic Kernel RAG Answer</div>
        <div style="white-space:pre-line;">${escapeHtml(d.answer)}</div>
        ${d.sources?.length ? `<div class="muted" style="margin-top:0.5rem;">Sources: ${d.sources.length} outline snippet(s)</div>` : ''}
        <div style="margin-top:0.6rem;">
          <button id="post-ai-to-wall-btn" class="btn btn-sm" type="button">Still stuck? Post to Doubt Wall</button>
        </div>
      </div>`;

    $('post-ai-to-wall-btn').addEventListener('click', () => {
      $('doubt-input').value = q;
      $('doubt-input').focus();
    });
  } catch {
    box.innerHTML = `<div class="error-text">Ask AI requires an active connection to the server.</div>`;
  }
});

// Modals (New Session, Outline, Teacher Answer)
document.querySelectorAll('.modal-close').forEach((btn) => {
  btn.addEventListener('click', () => {
    btn.closest('.modal-backdrop').classList.add('hidden');
  });
});

$('new-session-btn').addEventListener('click', () => {
  $('new-session-modal').classList.remove('hidden');
});

function wireFileReader(fileInputId, targetTextareaId) {
  $(fileInputId).addEventListener('change', async (e) => {
    const file = e.target.files?.[0];
    if (!file) return;
    const text = await file.text();
    $(targetTextareaId).value = text;
    showToast(`Loaded ${file.name}`);
  });
}

wireFileReader('new-session-file', 'new-session-outline');
wireFileReader('edit-outline-file', 'edit-outline-text');

$('new-session-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  const title = $('new-session-title').value.trim();
  const joinCode = $('new-session-code').value.trim();
  const courseOutlineText = $('new-session-outline').value.trim();
  const res = await apiFetch('/api/sessions', {
    method: 'POST',
    body: JSON.stringify({ title, joinCode: joinCode || null, courseOutlineText })
  });
  if (!res.ok) {
    showToast(res.data?.message || 'Failed to create session.');
    return;
  }
  $('new-session-modal').classList.add('hidden');
  $('new-session-form').reset();
  state.currentSessionId = res.data.id;
  await loadSessions();
  await joinHubGroups();
  await loadDoubts();
  showToast(`Session created! Join code: ${res.data.joinCode}`);
});

$('outline-modal-btn').addEventListener('click', () => {
  const s = getCurrentSession();
  if (!s) return;
  $('edit-outline-text').value = s.courseOutlineText || '';
  $('outline-modal').classList.remove('hidden');
});

$('outline-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  const res = await apiFetch(`/api/sessions/${state.currentSessionId}/outline`, {
    method: 'PUT',
    body: JSON.stringify({ courseOutlineText: $('edit-outline-text').value })
  });
  if (res.ok) {
    $('outline-modal').classList.add('hidden');
    await loadSessions();
    showToast('Course outline updated for AI RAG.');
  }
});

$('toggle-session-btn').addEventListener('click', async () => {
  const s = getCurrentSession();
  if (!s) return;
  const res = await apiFetch(`/api/sessions/${s.id}/status`, {
    method: 'PATCH',
    body: JSON.stringify({ isActive: !s.isActive })
  });
  if (res.ok) {
    await loadSessions();
    showToast(res.data.isActive ? 'Session reopened.' : 'Session closed.');
  }
});

$('answer-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  const res = await apiFetch(`/api/doubts/${state.answeringDoubtId}/answer`, {
    method: 'POST',
    body: JSON.stringify({
      teacherAnswer: $('answer-modal-text').value,
      markAnswered: true
    })
  });
  if (res.ok) {
    $('answer-modal').classList.add('hidden');
    await loadDoubts();
    if (!$('view-dashboard').classList.contains('hidden')) {
      await loadDashboard();
    }
    showToast('Doubt marked answered and queued for RAG embedding.');
  }
});

let dashCachedUsers = [];
let dashSelectedDept = '';

function getDepartmentName(session) {
  const code = (session.joinCode || '').trim();
  const match = code.match(/^[A-Za-z]+/);
  return match ? match[0].toUpperCase() : 'GENERAL';
}

function showDashDepartments() {
  $('dash-step-depts').classList.remove('hidden');
  $('dash-step-classes').classList.add('hidden');
  $('dash-step-students').classList.add('hidden');
  $('dash-back-depts-btn').classList.add('hidden');
  $('dash-back-classes-btn').classList.add('hidden');
  $('dash-drill-title').textContent = 'Departments';
  $('dash-drill-subtitle').textContent = 'Select a department to view its classes';

  const classes = getCsClasses();
  $('dash-step-depts').innerHTML = `<button class="btn" data-dept="Department of Computer Science" type="button">Department of Computer Science (${classes.length} ${classes.length === 1 ? 'class' : 'classes'})</button>`;
}

function getCsClasses() {
  const existing = state.sessions || [];
  const defaults = [
    { id: -1, title: 'Full Stack', joinCode: 'CS-FS101', isActive: true, createdAt: new Date().toISOString() },
    { id: -2, title: 'Agentic AI', joinCode: 'CS-AI202', isActive: true, createdAt: new Date().toISOString() }
  ];
  const merged = [...existing];
  for (const d of defaults) {
    if (!merged.some((s) => (s.title || '').toLowerCase().includes(d.title.toLowerCase()))) {
      merged.push(d);
    }
  }
  return merged;
}

function showDashClasses(dept) {
  dashSelectedDept = dept;
  $('dash-step-depts').classList.add('hidden');
  $('dash-step-classes').classList.remove('hidden');
  $('dash-step-students').classList.add('hidden');
  $('dash-back-depts-btn').classList.remove('hidden');
  $('dash-back-classes-btn').classList.add('hidden');
  $('dash-drill-title').textContent = `${dept} — Classes`;
  $('dash-drill-subtitle').textContent = 'Click a class to view enrolled students';

  const teacher = dashCachedUsers.find((u) => u.role === 'Teacher');
  const teacherName = teacher && teacher.displayName !== 'Prof. Ada Lovelace' ? teacher.displayName : 'Instructor';

  const classes = getCsClasses();
  $('dash-classes-body').innerHTML = classes.length
    ? classes.map((s) => `
      <tr>
        <td>${escapeHtml(s.title)}</td>
        <td>${escapeHtml(s.teacherName || teacherName)}</td>
        <td><span class="badge badge-blue">${escapeHtml(s.joinCode)}</span></td>
        <td><span class="badge ${s.isActive ? 'badge-green' : 'badge-muted'}">${s.isActive ? 'Active' : 'Closed'}</span></td>
        <td class="muted">${s.createdAt ? new Date(s.createdAt).toLocaleDateString() : '-'}</td>
        <td><button class="btn btn-primary btn-sm" data-view-class-students="${s.id}" type="button">View Students</button></td>
      </tr>
    `).join('')
    : `<tr><td colspan="6" class="muted">No classes in this department.</td></tr>`;
}

function showDashClassStudents(sessionId) {
  const session = getCsClasses().find((s) => s.id === sessionId);
  $('dash-step-depts').classList.add('hidden');
  $('dash-step-classes').classList.add('hidden');
  $('dash-step-students').classList.remove('hidden');
  $('dash-back-depts-btn').classList.add('hidden');
  $('dash-back-classes-btn').classList.remove('hidden');
  $('dash-drill-title').textContent = `${session ? session.title : 'Class'} — Enrolled Students`;
  $('dash-drill-subtitle').textContent = session ? `Join Code: ${session.joinCode}` : '';

  const students = dashCachedUsers.filter((u) => u.role === 'Student');
  $('dash-class-students-body').innerHTML = students.length
    ? students.map((u) => `
      <tr>
        <td>${escapeHtml(u.displayName)}</td>
        <td class="muted">${escapeHtml(u.username)}</td>
        <td class="muted">${new Date(u.createdAt).toLocaleDateString()}</td>
      </tr>
    `).join('')
    : `<tr><td colspan="3" class="muted">No students enrolled yet.</td></tr>`;
}

$('dash-browse-depts-btn')?.addEventListener('click', showDashDepartments);
$('dash-back-depts-btn')?.addEventListener('click', showDashDepartments);
$('dash-back-classes-btn')?.addEventListener('click', () => showDashClasses(dashSelectedDept));
$('dash-step-depts')?.addEventListener('click', (e) => {
  const btn = e.target.closest('[data-dept]');
  if (btn) showDashClasses(btn.dataset.dept);
});
$('dash-classes-body')?.addEventListener('click', (e) => {
  const btn = e.target.closest('[data-view-class-students]');
  if (btn) showDashClassStudents(Number(btn.dataset.viewClassStudents));
});

// Dashboard (PWA)
$('dash-t-new-session-btn')?.addEventListener('click', () => $('new-session-btn').click());
$('dash-t-outline-btn')?.addEventListener('click', () => $('outline-modal-btn').click());
$('dash-t-projector-btn')?.addEventListener('click', () => $('projector-btn').click());

async function loadDashboard() {
  if (!isTeacherOrAdmin()) return;
  const isAdmin = state.user?.role === 'Admin';
  $('dash-admin-section').classList.toggle('hidden', !isAdmin);
  $('dash-teacher-section').classList.toggle('hidden', isAdmin);

  const sessions = state.sessions || [];
  if (!isAdmin) {
    $('dash-teacher-classes-body').innerHTML = sessions.length
      ? sessions.map((s) => `
        <tr>
          <td>${escapeHtml(s.title)}</td>
          <td><span class="badge badge-blue">${escapeHtml(s.joinCode)}</span></td>
          <td><span class="badge ${s.isActive ? 'badge-green' : 'badge-muted'}">${s.isActive ? 'Active' : 'Closed'}</span></td>
          <td class="muted">${s.createdAt ? new Date(s.createdAt).toLocaleDateString() : '-'}</td>
        </tr>
      `).join('')
      : `<tr><td colspan="4" class="muted">No classes created yet.</td></tr>`;
    return;
  }

  $('stat-classes').textContent = sessions.length;
  $('stat-active-classes').textContent = sessions.filter((s) => s.isActive).length;

  if (state.user?.role === 'Admin') {
    const usersRes = await apiFetch('/api/auth/users');
    if (usersRes.ok && Array.isArray(usersRes.data)) {
      dashCachedUsers = usersRes.data;
      const teachers = usersRes.data.filter((u) => u.role === 'Teacher');
      const students = usersRes.data.filter((u) => u.role === 'Student');
      $('stat-teachers').textContent = teachers.length;
      $('stat-students').textContent = students.length;
    }
  } else {
    dashCachedUsers = [];
    $('stat-teachers').textContent = '-';
    $('stat-students').textContent = '-';
  }

  showDashDepartments();
}

function renderTopDoubtsChart(items) {
  const chart = $('top-doubts-chart');
  if (!items.length) {
    chart.innerHTML = `<div class="muted">No doubts recorded yet.</div>`;
    return;
  }

  const maxVotes = Math.max(1, ...items.map((i) => i.upvoteCount));
  chart.innerHTML = items.map((item) => {
    const pct = Math.max(6, Math.round((item.upvoteCount / maxVotes) * 100));
    return `
      <div class="chart-row">
        <div class="chart-label" title="${escapeHtml(item.questionText)}">
          ${escapeHtml(item.questionText)}
        </div>
        <div class="chart-bar-track">
          <div class="chart-bar-fill ${item.isAnswered ? 'answered' : ''}" style="width:${pct}%"></div>
        </div>
        <div style="text-align:right; font-weight:700;">▲ ${item.upvoteCount}</div>
      </div>`;
  }).join('');
}

function renderDashboardTable(rows) {
  const body = $('dash-table-body');
  if (!rows.length) {
    body.innerHTML = `<tr><td colspan="6" class="muted" style="text-align:center;">No doubts match current filters.</td></tr>`;
    return;
  }

  body.innerHTML = rows.map((r) => `
    <tr>
      <td><strong>▲ ${r.upvoteCount}</strong></td>
      <td>${escapeHtml(r.questionText)}</td>
      <td class="muted">${escapeHtml(r.sessionTitle)}</td>
      <td class="muted">${r.aiAnswer ? escapeHtml(r.aiAnswer.slice(0, 90)) + (r.aiAnswer.length > 90 ? '…' : '') : '—'}</td>
      <td><span class="badge ${r.isAnswered ? 'badge-green' : 'badge-amber'}">${r.isAnswered ? 'Answered' : 'Unanswered'}</span></td>
      <td>
        <button class="btn btn-sm ${r.isAnswered ? '' : 'btn-success'}" data-dash-toggle="${r.id}" data-answered="${r.isAnswered}" type="button">
          ${r.isAnswered ? 'Reopen' : 'Mark Answered'}
        </button>
      </td>
    </tr>
  `).join('');
}

$('dash-table-body').addEventListener('click', async (e) => {
  const btn = e.target.closest('[data-dash-toggle]');
  if (!btn) return;
  const id = Number(btn.dataset.dashToggle);
  const wasAnswered = btn.dataset.answered === 'true';
  const res = await apiFetch(`/api/doubts/${id}/answer`, {
    method: 'POST',
    body: JSON.stringify({ teacherAnswer: null, markAnswered: !wasAnswered })
  });
  if (res.ok) {
    await loadDashboard();
    if (state.currentSessionId) await loadDoubts();
  }
});

$('dash-session-filter').addEventListener('change', loadDashboard);
$('dash-status-filter').addEventListener('change', loadDashboard);
$('dash-search').addEventListener('input', loadDashboard);

// Admin Users
$('users-show-create-btn')?.addEventListener('click', () => {
  $('users-create-panel').classList.remove('hidden');
  $('users-existing-panel').classList.add('hidden');
});

$('users-show-existing-btn')?.addEventListener('click', async () => {
  $('users-create-panel').classList.add('hidden');
  $('users-existing-panel').classList.remove('hidden');
  await loadUsers();
});

$('admin-create-user-form')?.addEventListener('submit', async (e) => {
  e.preventDefault();
  const username = $('new-user-username').value.trim();
  const displayName = $('new-user-displayname').value.trim();
  const password = $('new-user-password').value;
  const res = await apiFetch('/api/auth/register', {
    method: 'POST',
    body: JSON.stringify({ username, displayName, password })
  });
  if (res.ok) {
    $('create-user-msg').textContent = `Created user "${username}"!`;
    e.target.reset();
    showToast(`Created user ${username}`);
  } else {
    $('create-user-msg').textContent = res.data?.message || 'Failed to create user.';
  }
});

async function loadUsers() {
  const res = await apiFetch('/api/auth/users');
  if (!res.ok) return;
  $('users-table-body').innerHTML = res.data.map((u) => `
    <tr>
      <td>${u.id}</td>
      <td>${escapeHtml(u.username)}</td>
      <td>${escapeHtml(u.displayName)}</td>
      <td>
        ${u.id === state.user.id
          ? `<span class="badge badge-blue">${escapeHtml(u.role)} (You)</span>`
          : `<select data-user-role="${u.id}" style="width:auto;">
          <option value="Student" ${u.role === 'Student' ? 'selected' : ''}>Student</option>
          <option value="Teacher" ${u.role === 'Teacher' ? 'selected' : ''}>Teacher</option>
          <option value="Admin" ${u.role === 'Admin' ? 'selected' : ''}>Admin</option>
        </select>`}
      </td>
      <td class="muted">${new Date(u.createdAt).toLocaleDateString()}</td>
    </tr>
  `).join('');
}

$('users-table-body').addEventListener('change', async (e) => {
  const sel = e.target.closest('[data-user-role]');
  if (!sel) return;
  const userId = Number(sel.dataset.userRole);
  const res = await apiFetch(`/api/auth/users/${userId}/role`, {
    method: 'PATCH',
    body: JSON.stringify({ role: sel.value })
  });
  if (res.ok) {
    showToast(`Updated role to ${sel.value}`);
  } else {
    showToast('Failed to update role.');
  }
});

// Boot
if (state.token && state.user) {
  enterApp();
}
