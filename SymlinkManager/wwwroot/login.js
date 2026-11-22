// Sign-in / first-run account setup. Standalone: it does not use api.js (whose 401 handling
// would redirect back here).
const $ = (id) => document.getElementById(id);
const form = $('auth-form');
let setup = false;

async function post(url, data) {
  const res = await fetch(url, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data),
  });
  if (res.ok) return;
  let msg = 'Request failed (' + res.status + ')';
  try { const b = await res.json(); if (b && b.error) msg = b.error; } catch (e) { /* keep default */ }
  throw new Error(msg);
}

function show(mode) {
  setup = mode === 'setup';
  $('auth-title').textContent = setup ? 'Create your account' : 'Sign in';
  $('auth-intro').textContent = setup
    ? 'No account exists yet. Choose a username and password, and enter the setup code that was printed in the server log (docker compose logs symlink-manager).'
    : '';
  $('auth-submit').textContent = setup ? 'Create account' : 'Sign in';
  $('password').autocomplete = setup ? 'new-password' : 'current-password';
  $('setup-only').hidden = !setup;
  $('confirm').required = $('code').required = setup;
  form.hidden = false;
  $('username').focus();
}

form.addEventListener('submit', async (ev) => {
  ev.preventDefault();
  const err = $('auth-error');
  err.textContent = '';
  const username = $('username').value.trim();
  const password = $('password').value;
  if (setup) {
    if (password.length < 8) { err.textContent = 'Password must be at least 8 characters.'; return; }
    if (password !== $('confirm').value) { err.textContent = 'Passwords do not match.'; return; }
  }
  const btn = $('auth-submit');
  btn.disabled = true;
  try {
    if (setup) await post('api/auth/setup', { username, password, code: $('code').value });
    else await post('api/auth/login', { username, password });
    location.replace('./');
  } catch (e) {
    err.textContent = e.message;
    $('password').value = '';
    btn.disabled = false;
  }
});

(async function init() {
  try {
    const s = await (await fetch('api/auth/status')).json();
    if (s.authenticated) { location.replace('./'); return; }
    show(s.setupRequired ? 'setup' : 'login');
  } catch (e) {
    $('auth-title').textContent = 'Cannot reach the server';
  }
})();
