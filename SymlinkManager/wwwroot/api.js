// Thin fetch wrappers. All errors become Error(message from server).
async function request(url, options) {
  let res;
  try {
    res = await fetch(url, options);
  } catch (e) {
    throw new Error('Network error: ' + e.message);
  }
  let body = null;
  try { body = await res.json(); } catch (e) { body = null; }
  if (res.status === 401) { location.href = 'login.html'; throw new Error('Signed out.'); }
  if (!res.ok) {
    const msg = body && body.error ? body.error : 'Request failed (' + res.status + ')';
    throw new Error(msg);
  }
  return body;
}

function qs(params) {
  return Object.keys(params)
    .map((k) => encodeURIComponent(k) + '=' + encodeURIComponent(params[k] == null ? '' : params[k]))
    .join('&');
}

function postJson(url, data) {
  return request(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(data),
  });
}

export const api = {
  config: () => request('api/config'),
  disk: () => request('api/disk'),
  authStatus: () => request('api/auth/status'),
  logout: () => postJson('api/auth/logout', {}),
  list: (root, path) => request('api/' + root + '/list?' + qs({ path })),
  links: (sourcePath, libraryPath) => request('api/links?' + qs({ sourcePath, libraryPath })),
  relatedLinks: (sourcePath, libraryPath) => request('api/links/related?' + qs({ sourcePath, libraryPath })),
  sourceLinks: (path) => request('api/source/links?' + qs({ path })),
  createLink: (sourcePath, libraryDir, name) => postJson('api/links', { sourcePath, libraryDir, name }),
  createFolder: (libraryDir, name) => postJson('api/library/folders', { libraryDir, name }),
  replace: (libraryPath) => postJson('api/links/replace', { libraryPath }),
  info: (root, path) => request('api/' + root + '/info?' + qs({ path })),
  size: (root, path) => request('api/' + root + '/size?' + qs({ path })),
  deleteEntry: (path) => postJson('api/library/delete', { path }),
  renameEntry: (path, name) => postJson('api/library/rename', { path, name }),
};
