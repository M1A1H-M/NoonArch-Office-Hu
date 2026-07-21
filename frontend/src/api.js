async function request(path, options = {}) {
  const headers = { ...(options.headers || {}) }
  if (options.body && !(options.body instanceof FormData)) headers['Content-Type'] = 'application/json'
  const response = await fetch(path, { credentials: 'include', ...options, headers })
  const body = response.status === 204 ? null : await response.json().catch(() => null)
  if (!response.ok) {
    const error = new Error(body?.error || `Request failed (${response.status})`)
    error.status = response.status
    throw error
  }
  return body
}

export const api = {
  authStatus: () => request('/api/auth/status'),
  setupAdmin: (username, password) => request('/api/auth/setup', { method: 'POST', body: JSON.stringify({ username, password }) }),
  login: (username, password) => request('/api/auth/login', { method: 'POST', body: JSON.stringify({ username, password }) }),
  logout: () => request('/api/auth/logout', { method: 'POST' }),
  bootstrap: () => request('/api/bootstrap'),
  intakes: (status = '') => request(`/api/intakes${status ? `?status=${encodeURIComponent(status)}` : ''}`),
  intake: (id) => request(`/api/intakes/${id}`),
  createIntake: (form) => request('/api/intakes', { method: 'POST', body: form }),
  updateIntake: (id, payload) => request(`/api/intakes/${id}`, { method: 'PUT', body: JSON.stringify(payload) }),
  addAttachment: (id, form) => request(`/api/intakes/${id}/attachments`, { method: 'POST', body: form }),
  approve: (intakeId, itemId, decidedBy = 'Administrator') => request(`/api/intakes/${intakeId}/actions/${itemId}/approve`, { method: 'POST', body: JSON.stringify({ decidedBy }) }),
  reject: (intakeId, itemId, reason = '') => request(`/api/intakes/${intakeId}/actions/${itemId}/reject`, { method: 'POST', body: JSON.stringify({ decidedBy: 'Administrator', reason }) }),
  retry: (intakeId, itemId) => request(`/api/intakes/${intakeId}/actions/${itemId}/retry`, { method: 'POST', body: JSON.stringify({ decidedBy: 'Administrator' }) }),
  pause: (intakeId) => request(`/api/intakes/${intakeId}/pause`, { method: 'POST', body: JSON.stringify({ decidedBy: 'Administrator' }) }),
  resume: (intakeId) => request(`/api/intakes/${intakeId}/resume`, { method: 'POST', body: JSON.stringify({ decidedBy: 'Administrator' }) }),
  stop: (intakeId) => request(`/api/intakes/${intakeId}/stop`, { method: 'POST', body: JSON.stringify({ decidedBy: 'Administrator', reason: 'Stopped by administrator' }) }),
  updatePolicies: (policies) => request('/api/policies', { method: 'PUT', body: JSON.stringify({ policies }) }),
  testConnector: (id) => request(`/api/connectors/${id}/test`, { method: 'POST' }),
  updateConnector: (id, payload) => request(`/api/connectors/${id}`, { method: 'PUT', body: JSON.stringify(payload) }),
  audit: () => request('/api/audit?limit=200'),
  updateSettings: (payload) => request('/api/settings', { method: 'PUT', body: JSON.stringify(payload) }),
}
