const PLUGIN_ID = '8b48c06b-a6cb-40bf-a5d7-05ebb9ec0deb';
const SECRET_SENTINEL_PREFIX = '***SECRET-UNCHANGED';
const SETTINGS_MARKER = '/Plugin/Metia/Settings';
const WHOLE_NUMBER_PATTERN = /^\d+$/;
const MAX_INT32 = 2147483647;
const EVENT_GROUPS = [
  { title: 'Matching', events: [
    { key: 'ReleaseSaved', label: 'Episode Matched (Release Saved)', desc: 'Notify when a video file is matched to an episode release.' },
    { key: 'MappingFailed', label: 'Manual Interaction Needed (Mapping Failed)', desc: 'Notify when automatic release matching fails without being cancelled.' },
    { key: 'ReleaseDeleted', label: 'Release Deleted', desc: 'Notify when a matched release is removed from a video file.' }
  ] },
  { title: 'Video Files', events: [
    { key: 'VideoFileDetected', label: 'Video File Detected', desc: 'Notify when a new video file is detected on disk.' },
    { key: 'VideoFileHashed', label: 'Video File Hashed', desc: 'Notify when a new video file finishes hashing.' },
    { key: 'VideoFileRelocated', label: 'Video File Relocated', desc: 'Notify when a video file is moved or renamed.' },
    { key: 'VideoFileDeleted', label: 'Video File Deleted', desc: 'Notify when a video file is deleted.' }
  ] },
  { title: 'Library', events: [
    { key: 'SeriesAdded', label: 'Series Added', desc: 'Notify when a new series is added to the library.' },
    { key: 'SeriesRemoved', label: 'Series Removed', desc: 'Notify when a series is removed from the library.' }
  ] },
  { title: 'Server', events: [
    { key: 'PluginInstalledOrUpdated', label: 'Plugin Installed or Updated', desc: 'Notify when Shoko installs or updates a plugin while running.' },
    { key: 'ServerRestartRequired', label: 'Server Restart Required', desc: 'Notify when Shoko first requires a restart and show its reasons.' }
  ] }
];
const EVENT_DEFINITIONS = EVENT_GROUPS.flatMap(group => group.events);
const els = {
  dirtyBadge: document.getElementById('dirty-badge'),
  settingsSaveBar: document.getElementById('settings-save-bar'),
  templatesSaveBar: document.getElementById('templates-save-bar'),
  batchingDetail: document.getElementById('batching-detail'),
  statusBanner: document.getElementById('status-banner'),
  authPanel: document.getElementById('auth-panel'),
  authForm: document.getElementById('auth-form'),
  authKeyInput: document.getElementById('auth-key-input'),
  authSubmitBtn: document.getElementById('auth-submit-btn'),
  settingsForm: document.getElementById('settings-form'),
  webhookUrl: document.getElementById('webhook-url'),
  webhookRevealBtn: document.getElementById('webhook-reveal-btn'),
  webhookClearBtn: document.getElementById('webhook-clear-btn'),
  webUiBaseUrl: document.getElementById('webui-base-url'),
  senderName: document.getElementById('sender-name'),
  avatarUrl: document.getElementById('avatar-url'),
  instanceName: document.getElementById('instance-name'),
  eventsList: document.getElementById('events-list'),
  batchingEnabled: document.getElementById('batching-enabled'),
  resetConfirmBox: document.getElementById('reset-confirm-box'),
  resetCancelBtn: document.getElementById('reset-cancel-btn'),
  resetConfirmBtn: document.getElementById('reset-confirm-btn'),
  testWebhookBtn: document.getElementById('test-webhook-btn'),
  resetTemplatesBtn: document.getElementById('reset-templates-btn'),
  discardBtn: document.getElementById('discard-btn'),
  saveBtn: document.getElementById('save-btn'),
  tabBar: document.getElementById('tab-bar'),
  tabSettingsBtn: document.getElementById('tab-settings-btn'),
  tabTemplatesBtn: document.getElementById('tab-templates-btn'),
  templatesPanel: document.getElementById('templates-panel'),
  templateCardSelect: document.getElementById('template-card-select'),
  templateModeVisualBtn: document.getElementById('template-mode-visual-btn'),
  templateModeRawBtn: document.getElementById('template-mode-raw-btn'),
  templateVisualEditor: document.getElementById('template-visual-editor'),
  templateTitle: document.getElementById('template-title'),
  templateDescription: document.getElementById('template-description'),
  templateColorPicker: document.getElementById('template-color-picker'),
  templateColorText: document.getElementById('template-color-text'),
  templateShowPoster: document.getElementById('template-show-poster'),
  templateShowBackdrop: document.getElementById('template-show-backdrop'),
  templateArtworkNote: document.getElementById('template-artwork-note'),
  templateFieldsList: document.getElementById('template-fields-list'),
  templateAddFieldBtn: document.getElementById('template-add-field-btn'),
  templateFieldCount: document.getElementById('template-field-count'),
  templateRawEditor: document.getElementById('template-raw-editor'),
  templateRawLabel: document.getElementById('template-raw-label'),
  templateRawJson: document.getElementById('template-raw-json'),
  templateRawError: document.getElementById('template-raw-error'),
  tokenGroups: document.getElementById('token-groups'),
  previewSourceField: document.getElementById('preview-source-field'),
  previewSource: document.getElementById('preview-source'),
  embedPreview: document.getElementById('embed-preview'),
  templatesDiscardBtn: document.getElementById('templates-discard-btn'),
  templatesSaveBtn: document.getElementById('templates-save-btn')
};

// Numeric batching settings; `fallback` mirrors the server defaults when the loaded config omits Batching.
const BATCHING_FIELDS = [
  { key: 'WindowSeconds', label: 'Debounce Window (Seconds)', fallback: 30, input: document.getElementById('batching-window'), error: document.getElementById('batching-window-error') },
  { key: 'MaxWaitSeconds', label: 'Max Wait (Seconds)', fallback: 120, input: document.getElementById('batching-maxwait'), error: document.getElementById('batching-maxwait-error') },
  { key: 'MinimumBatchSize', label: 'Minimum Batch Size', fallback: 2, input: document.getElementById('batching-minsize'), error: document.getElementById('batching-minsize-error') }
];

const BEHAVIOUR_FIELDS = [
  ['MatchPolicy', 'policy', 'NewImportsAndResolved'],
  ['LegacyWindowMinutes', 'legacy', 10],
  ['MappingCorrections', 'corrections', false],
  ['ProtectExistingLibrary', 'protect', true],
  ['NotifyReimports', 'reimports', true],
  ['PreventDuplicates', 'dedup', true],
  ['FileCooldownMinutes', 'cooldown', 10],
  ['UnresolvedReminderHours', 'reminder', 0],
  ['RememberHistory', 'remember', true]
].map(([key, id, fallback]) => ({ key, fallback, input: document.getElementById(`behaviour-${id}`) }));
const BEHAVIOUR_PATH = SETTINGS_MARKER + '/Behaviour';
const HISTORY_MESSAGES = {
  'clear-delivery': 'Clear delivery receipts? Metia keeps the observed library state and queues no replay.',
  rebuild: 'Scan the current library to refresh the baseline silently? Applicable delivery receipts are kept.',
  reset: 'Clear observations and delivery receipts, then establish a new protected baseline?'
};
let pendingHistoryAction = null;

/** @typedef {{Name: string, Value: string, Inline: boolean}} TemplateField One embed field. */
/**
 * @typedef {Object} TemplateCard One notification template.
 * @property {string|null} Title
 * @property {string|null} Description
 * @property {string|null} Color `#RRGGBB` (or any text the server accepts), null for none.
 * @property {boolean} ShowPoster
 * @property {boolean} ShowBackdrop
 * @property {TemplateField[]} Fields
 */
/**
 * @typedef {Object} TemplatesState Everything the Templates tab tracks.
 * @property {boolean} loaded True once a GET succeeded; the editor is hidden until then.
 * @property {Object<string, TemplateCard>|null} saved Last server copy, keyed by card key.
 * @property {Object<string, Object<string, string|null>>} sampleTokens Sample token values per card key.
 * @property {Object<string, Object>} serverEventPreviews Rendered sample embeds for server events.
 * @property {Object<string, TemplateCard>|null} draft Working copy being edited.
 * @property {string|null} cleanSnapshot JSON of the draft when it was last clean.
 * @property {string} activeCard Key of the card shown in the editor.
 * @property {'visual'|'raw'} mode Active editor mode.
 * @property {string|null} rawError Raw JSON parse/shape error, null when the JSON is valid.
 * @property {HTMLElement|null} lastFocusedInput Target for token chip insertion.
 */

const state = {
  apiBase: deriveApiBase(),
  apiKey: '',
  configId: null,
  loadedConfig: null,
  cleanSnapshot: null,
  webhook: { sentinel: null, cleared: false },
  busy: false,
  activeTab: 'settings',
  settingsDirty: false,
  /** @type {TemplatesState} */
  templates: {
    loaded: false,
    saved: null,
    sampleTokens: {},
    serverEventPreviews: {},
    draft: null,
    cleanSnapshot: null,
    activeCard: TEMPLATE_CARDS[0].key,
    mode: 'visual',
    rawError: null,
    lastFocusedInput: null
  }
};

function deriveApiBase() {
  const path = window.location.pathname || '';
  const idx = path.toLowerCase().indexOf(SETTINGS_MARKER.toLowerCase());
  if (idx > 0) return path.slice(0, idx).replace(/\/+$/, '') || '/api/v3';
  return '/api/v3';
}

function resolveStoredApiKey() {
  try {
    const persisted = JSON.parse(sessionStorage.getItem('state') || '{}');
    if (persisted && persisted.apiSession && typeof persisted.apiSession.apikey === 'string' && persisted.apiSession.apikey) {
      return persisted.apiSession.apikey;
    }
  } catch (err) {
    console.debug('Unable to read Shoko sessionStorage state:', err);
  }
  try {
    const remembered = JSON.parse(localStorage.getItem('apiSession') || '{}');
    if (remembered && typeof remembered.apikey === 'string' && remembered.apikey) {
      return remembered.apikey;
    }
  } catch (err) {
    console.debug('Unable to read Shoko localStorage apiSession:', err);
  }
  return '';
}

function renderEventToggles() {
  const groups = EVENT_GROUPS.map(({ title, events }) => {
    const group = document.createElement('section');
    group.className = 'metia-toggle-list';

    const heading = document.createElement('h3');
    heading.className = 'event-group-title';
    heading.id = `event-group-${title.toLowerCase().replaceAll(' ', '-')}`;
    heading.textContent = title;
    group.setAttribute('aria-labelledby', heading.id);
    group.append(heading, ...events.map(createEventToggle));
    return group;
  });
  els.eventsList.replaceChildren(...groups);
}

function createEventToggle(def) {
  const label = document.createElement('label');
  label.className = 'metia-toggle';
  label.htmlFor = `evt-${def.key}`;

  const meta = document.createElement('span');
  const name = document.createElement('span');
  name.textContent = def.label;

  const desc = document.createElement('span');
  desc.className = 'metia-help';
  desc.textContent = def.desc;
  meta.append(name, desc);

  const checkbox = document.createElement('input');
  checkbox.type = 'checkbox';
  checkbox.className = 'metia-switch';
  checkbox.setAttribute('role', 'switch');
  checkbox.id = `evt-${def.key}`;
  checkbox.dataset.eventKey = def.key;
  checkbox.addEventListener('change', updateDirtyState);

  label.append(meta, checkbox);
  return label;
}

// Successful results close on their own after this long, as the Web UI's toasts do. Problems stay until closed.
const TOAST_AUTO_CLOSE_MS = 4000;
let toastTimer = 0;
let toastRemaining = 0;
let toastStarted = 0;

/** Closes the toast after `ms`; the pointer resting on it pauses the countdown (see wireEvents). */
function startToastTimer(ms) {
  toastRemaining = ms;
  toastStarted = Date.now();
  toastTimer = setTimeout(clearBanner, ms);
}

/**
 * Shows one result as a toast at the top right, drawn like the Shoko Web UI's own (a plugin page cannot use those:
 * the Web UI shows it in an iframe with no message bridge). A new result replaces the last one.
 * @param {string} theme Shoko's message theme: Important (success), Primary, Warning or Danger.
 */
function showBanner(theme, title, lines) {
  const normalized = String(theme || 'Primary').toLowerCase();
  const themeKey = ['important', 'warning', 'danger', 'primary'].includes(normalized) ? normalized : 'primary';
  const autoClose = themeKey === 'important' || themeKey === 'primary';

  if (toastTimer) clearTimeout(toastTimer);
  toastTimer = 0;
  els.statusBanner.className = `metia-toast theme-${themeKey}`;
  els.statusBanner.setAttribute('role', themeKey === 'danger' ? 'alert' : 'status');
  els.statusBanner.replaceChildren();

  const text = document.createElement('div');
  text.className = 'metia-toast-text';

  if (title) {
    const heading = document.createElement('strong');
    heading.className = 'banner-title';
    heading.textContent = title;
    text.appendChild(heading);
  }

  if (Array.isArray(lines) && lines.length === 1) {
    const msg = document.createElement('span');
    msg.textContent = lines[0];
    text.appendChild(msg);
  } else if (Array.isArray(lines) && lines.length > 0) {
    const list = document.createElement('ul');
    list.className = 'banner-list';
    for (const line of lines) {
      const item = document.createElement('li');
      item.textContent = line;
      list.appendChild(item);
    }
    text.appendChild(list);
  }

  const close = document.createElement('button');
  close.type = 'button';
  close.className = 'metia-toast-close';
  close.setAttribute('aria-label', 'Close');
  close.addEventListener('click', clearBanner);

  els.statusBanner.append(text, close);

  if (autoClose) {
    const progress = document.createElement('span');
    progress.className = 'metia-toast-progress';
    els.statusBanner.appendChild(progress);
    startToastTimer(TOAST_AUTO_CLOSE_MS);
  }
}

function clearBanner() {
  if (toastTimer) clearTimeout(toastTimer);
  toastTimer = 0;
  toastRemaining = 0;
  els.statusBanner.className = 'metia-toast hidden';
  els.statusBanner.replaceChildren();
}

function setBusy(busy) {
  state.busy = busy;
  const controls = [
    ...els.settingsForm.querySelectorAll('input, button, select'),
    ...els.templatesPanel.querySelectorAll('input, button, textarea, select'),
    ...els.tabBar.querySelectorAll('button')
  ];
  for (const el of controls) {
    el.disabled = busy;
  }
  els.authSubmitBtn.disabled = busy;
  els.authKeyInput.disabled = busy;
  if (!busy) {
    updateDirtyState();
    updateTemplatesControls();
  }
}

function updateWebhookControls() {
  const hasTyped = els.webhookUrl.value.length > 0;
  els.webhookRevealBtn.classList.toggle('hidden', !hasTyped);
  if (!hasTyped) {
    els.webhookUrl.type = 'password';
    els.webhookRevealBtn.textContent = 'Show';
    els.webhookRevealBtn.setAttribute('aria-pressed', 'false');
  }

  if (state.webhook.sentinel) {
    els.webhookClearBtn.classList.remove('hidden');
    if (state.webhook.cleared && !hasTyped) {
      els.webhookUrl.placeholder = 'Cleared — enter a new webhook URL or Discard';
      els.webhookClearBtn.textContent = 'Undo Clear';
    } else {
      els.webhookUrl.placeholder = 'Configured — leave blank to keep existing';
      els.webhookClearBtn.textContent = 'Clear';
    }
  } else {
    els.webhookClearBtn.classList.add('hidden');
    els.webhookUrl.placeholder = 'https://discord.com/api/webhooks/...';
  }
}

function buildPayload() {
  const typedWebhook = els.webhookUrl.value.trim();
  let discordWebhookUrl = '';
  if (typedWebhook.length > 0) {
    discordWebhookUrl = typedWebhook;
  } else if (state.webhook.cleared) {
    discordWebhookUrl = '';
  } else if (state.webhook.sentinel) {
    discordWebhookUrl = state.webhook.sentinel;
  } else if (state.loadedConfig && state.loadedConfig.DiscordWebhookUrl === null) {
    discordWebhookUrl = null;
  }

  // Seed from the loaded config so event keys this page does not render yet still survive a save.
  const enabledEvents = { ...(state.loadedConfig && state.loadedConfig.EnabledEvents) };
  for (const def of EVENT_DEFINITIONS) {
    const cb = document.getElementById(`evt-${def.key}`);
    enabledEvents[def.key] = Boolean(cb && cb.checked);
  }

  const payload = {
    DiscordWebhookUrl: discordWebhookUrl,
    ShokoWebUiBaseUrl: els.webUiBaseUrl.value.trim() || null,
    SenderName: els.senderName.value.trim() || null,
    AvatarUrl: els.avatarUrl.value.trim() || null,
    InstanceName: els.instanceName.value.trim() || null,
    EnabledEvents: enabledEvents,
    Batching: buildBatchingPayload()
  };
  return payload;
}

function isWholeNumberInInt32Range(text) {
  if (!WHOLE_NUMBER_PATTERN.test(text)) return false;
  const value = Number(text);
  return Number.isSafeInteger(value) && value <= MAX_INT32;
}

/** Reads the batching controls; non-integer text is kept verbatim so dirty tracking works and save-time validation can reject it. */
function buildBatchingPayload() {
  const batching = { Enabled: els.batchingEnabled.checked };
  for (const field of BATCHING_FIELDS) {
    const text = field.input.value.trim();
    batching[field.key] = isWholeNumberInInt32Range(text) ? Number(text) : text;
  }
  return batching;
}

function normalizeForComparison(cfg) {
  const events = cfg.EnabledEvents || {};
  const normalizedEvents = {};
  for (const def of EVENT_DEFINITIONS) {
    normalizedEvents[def.key] = Boolean(events[def.key]);
  }
  const batching = cfg.Batching || {};
  const normalizedBatching = { Enabled: Boolean(batching.Enabled) };
  for (const field of BATCHING_FIELDS) {
    normalizedBatching[field.key] = String(batching[field.key]);
  }
  return JSON.stringify({
    DiscordWebhookUrl: cfg.DiscordWebhookUrl || '',
    ShokoWebUiBaseUrl: cfg.ShokoWebUiBaseUrl || '',
    SenderName: cfg.SenderName || '',
    AvatarUrl: cfg.AvatarUrl || '',
    InstanceName: cfg.InstanceName || '',
    EnabledEvents: normalizedEvents,
    Batching: normalizedBatching
  });
}

function clearBatchingFieldErrors() {
  for (const field of BATCHING_FIELDS) {
    field.error.textContent = '';
    field.error.classList.add('hidden');
  }
}

function updateDirtyState() {
  if (!state.cleanSnapshot) return;
  const dirty = normalizeForComparison(buildPayload()) !== state.cleanSnapshot;
  state.settingsDirty = dirty;
  const anySettingsDirty = dirty || behaviourDirty();
  els.settingsSaveBar.classList.toggle('hidden', !anySettingsDirty);
  syncBehaviourControls();
  refreshDirtyBadge();
  if (!state.busy) {
    els.saveBtn.disabled = !anySettingsDirty;
    els.discardBtn.disabled = !anySettingsDirty;
  }
}

function refreshDirtyBadge() {
  els.dirtyBadge.classList.toggle('hidden', !(state.settingsDirty || behaviourDirty() || isTemplatesDirty()));
}

/** The batching settings apply only while batching is on, so they show only then. */
function syncBatchingDetail() {
  els.batchingDetail.classList.toggle('hidden', !els.batchingEnabled.checked);
}

function applyConfigToForm(config) {
  state.loadedConfig = config;
  applyBehaviour(config.NotificationBehaviour);
  const rawWebhook = typeof config.DiscordWebhookUrl === 'string' ? config.DiscordWebhookUrl : '';
  if (rawWebhook.startsWith(SECRET_SENTINEL_PREFIX)) {
    state.webhook = { sentinel: rawWebhook, cleared: false };
    els.webhookUrl.value = '';
  } else {
    state.webhook = { sentinel: null, cleared: false };
    els.webhookUrl.value = rawWebhook;
  }

  els.webUiBaseUrl.value = config.ShokoWebUiBaseUrl || '';
  els.senderName.value = config.SenderName || '';
  els.avatarUrl.value = config.AvatarUrl || '';
  els.instanceName.value = config.InstanceName || '';

  const events = config.EnabledEvents || {};
  for (const def of EVENT_DEFINITIONS) {
    const cb = document.getElementById(`evt-${def.key}`);
    if (cb) cb.checked = Boolean(events[def.key]);
  }

  const batching = config.Batching || {};
  els.batchingEnabled.checked = Boolean(batching.Enabled);
  syncBatchingDetail();
  for (const field of BATCHING_FIELDS) {
    const stored = batching[field.key];
    field.input.value = String(stored === undefined || stored === null ? field.fallback : stored);
  }
  clearBatchingFieldErrors();

  updateWebhookControls();
  state.cleanSnapshot = normalizeForComparison(buildPayload());
  updateDirtyState();
}

async function apiFetch(relativePath, options = {}) {
  const headers = new Headers(options.headers || {});
  if (state.apiKey) headers.set('apikey', state.apiKey);
  if (options.body !== undefined && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  const response = await fetch(`${state.apiBase}${relativePath}`, {
    ...options,
    headers,
    cache: 'no-store'
  });

  if (response.status === 401) {
    const err = new Error('Authorisation required. Enter an administrator Shoko API key or open Settings via Shoko Web UI.');
    err.status = 401;
    throw err;
  }

  if (response.status === 403) {
    const err = new Error('Administrator privileges required.');
    err.status = 403;
    throw err;
  }

  const text = await response.text();
  let data = null;
  if (text) {
    try { data = JSON.parse(text); } catch (_) { data = text; }
  }

  if (!response.ok) {
    const msg = (data && (data.title || data.detail || data.Message)) || `Request failed (HTTP ${response.status}).`;
    const err = new Error(msg);
    err.status = response.status;
    err.data = data;
    throw err;
  }

  return data;
}

function formatValidationErrors(errorMap) {
  const lines = [];
  if (!errorMap || typeof errorMap !== 'object') return lines;
  for (const [field, messages] of Object.entries(errorMap)) {
    if (!Array.isArray(messages)) continue;
    for (const msg of messages) {
      lines.push(field ? `${field}: ${msg}` : msg);
    }
  }
  return lines;
}

/** Hides every authenticated view (tabs, settings, templates) and prompts for an API key. */
function showAuthPanel() {
  state.apiKey = '';
  state.activeTab = 'settings';
  renderActiveTab();
  els.dirtyBadge.classList.add('hidden');
  els.settingsForm.classList.add('hidden');
  els.templatesPanel.classList.add('hidden');
  els.tabBar.classList.add('hidden');
  els.authPanel.classList.remove('hidden');
}

function handleAuthOrError(err) {
  if (err.status === 401) {
    showAuthPanel();
    showBanner('Warning', 'API Key Required', [err.message]);
    return;
  }
  if (err.status === 403) {
    showAuthPanel();
    showBanner('Danger', 'Access Denied', ['Administrator privileges required.']);
    return;
  }
  // Configuration errors use lower-case `errors`; the Templates endpoint uses `Errors`.
  const extra = formatValidationErrors(err.data && (err.data.errors || err.data.Errors));
  showBanner('Danger', 'Error', extra.length > 0 ? extra : [err.message || 'An unexpected error occurred.']);
}

async function discoverAndLoad(preserveBanner = false) {
  if (!preserveBanner) clearBanner();
  setBusy(true);
  try {
    if (!state.configId) {
      // The configuration is hidden so the plugin catalog shows no gear; the list leaves hidden ones out unless asked.
      const configs = await apiFetch(`/Configuration?pluginID=${encodeURIComponent(PLUGIN_ID)}&hidden=true`);
      const entry = Array.isArray(configs) && configs.length > 0 ? configs[0] : null;
      const id = entry && (entry.ID || entry.id);
      if (!id) throw new Error('Metia configuration was not found on the server.');
      state.configId = id;
    }

    const config = await apiFetch(`/Configuration/${encodeURIComponent(state.configId)}`);
    els.authPanel.classList.add('hidden');
    els.tabBar.classList.remove('hidden');
    renderActiveTab();
    applyConfigToForm(config);
  } catch (err) {
    handleAuthOrError(err);
  } finally {
    setBusy(false);
  }
}

/** Writes server-side `Batching.<Key>` validation messages beside their inputs. */
function showBatchingFieldErrors(errorMap) {
  if (!errorMap || typeof errorMap !== 'object') return;
  for (const field of BATCHING_FIELDS) {
    const messages = errorMap[`Batching.${field.key}`];
    if (!Array.isArray(messages) || messages.length === 0) continue;
    field.error.textContent = messages.join(' ');
    field.error.classList.remove('hidden');
  }
}

/** Client-side whole-number check; range rules stay with the server. Returns true when every input is valid. */
function validateBatchingInputs() {
  const lines = [];
  for (const field of BATCHING_FIELDS) {
    if (isWholeNumberInInt32Range(field.input.value.trim())) continue;
    field.error.textContent = 'Enter a whole number.';
    field.error.classList.remove('hidden');
    lines.push(`${field.label}: Enter a whole number.`);
  }
  if (lines.length > 0) showBanner('Danger', 'Validation Failed', lines);
  return lines.length === 0;
}

async function renderActionResult(result, fallbackSuccess) {
  const validationLines = formatValidationErrors(result && result.ValidationErrors);

  if (validationLines.length > 0) {
    showBatchingFieldErrors(result.ValidationErrors);
    showBanner('Danger', 'Validation Failed', validationLines);
    return false;
  }

  let succeeded = true;
  if (result && Array.isArray(result.Messages) && result.Messages.length > 0) {
    const first = result.Messages[0];
    const lines = result.Messages.map(m => m.Message).filter(Boolean);
    showBanner(first.Theme || 'Primary', first.Title || null, lines);
    // Shoko reports a failed action as HTTP 200 with a Danger message.
    succeeded = String(first.Theme).toLowerCase() !== 'danger';
  } else if (fallbackSuccess) {
    showBanner('Important', null, [fallbackSuccess]);
  }

  if (result && result.Refresh) {
    await discoverAndLoad(true);
  }
  return succeeded;
}

function normalizeBehaviour(settings = {}) {
  const values = Object.fromEntries(BEHAVIOUR_FIELDS.map(({ key, fallback }) => [key, settings?.[key] ?? fallback]));
  if (typeof values.MatchPolicy === 'number') {
    values.MatchPolicy = ['NewImportsAndResolved', 'NewImportsOnly', 'AllChanges', 'LegacyAgeFilter'][values.MatchPolicy] || 'NewImportsAndResolved';
  }
  return values;
}

function readBehaviour() {
  return Object.fromEntries(BEHAVIOUR_FIELDS.map(({ key, input, fallback }) => {
    if (typeof fallback === 'boolean') return [key, input.checked];
    if (typeof fallback === 'number') return [key, input.value === '' ? null : Number(input.value)];
    return [key, input.value];
  }));
}

function applyBehaviour(settings) {
  const values = normalizeBehaviour(settings);
  for (const { key, input, fallback } of BEHAVIOUR_FIELDS) {
    if (typeof fallback === 'boolean') input.checked = values[key];
    else input.value = String(values[key]);
  }
  syncBehaviourControls();
}

function behaviourDirty() {
  return !!state.loadedConfig &&
    JSON.stringify(readBehaviour()) !== JSON.stringify(normalizeBehaviour(state.loadedConfig.NotificationBehaviour));
}

function syncBehaviourControls() {
  const values = readBehaviour();
  const legacy = values.MatchPolicy === 'LegacyAgeFilter';
  const configurableCorrections = values.MatchPolicy === 'NewImportsAndResolved';
  document.getElementById('behaviour-legacy-field').classList.toggle('hidden', !legacy);
  document.getElementById('behaviour-corrections-field').classList.toggle('hidden', !configurableCorrections);
  const effective = document.getElementById('behaviour-corrections-effective');
  effective.classList.toggle('hidden', configurableCorrections);
  effective.textContent = values.MatchPolicy === 'AllChanges' || legacy
    ? 'Mapping corrections are included in this mode.'
    : 'Mapping corrections are off in this mode.';
  for (const id of ['cooldown', 'reminder']) {
    document.getElementById(`behaviour-${id}-field`).classList.toggle('hidden', !values.PreventDuplicates);
  }
  document.getElementById('behaviour-protect-warning').classList.toggle('hidden', values.ProtectExistingLibrary);
}

function showHistoryConfirmation(action) {
  pendingHistoryAction = action;
  document.getElementById('history-confirm-message').textContent = HISTORY_MESSAGES[action] || '';
  document.getElementById('history-confirm-box').classList.toggle('hidden', !action);
  if (action) document.getElementById('history-cancel').focus();
}

async function confirmHistory() {
  if (state.busy || !pendingHistoryAction) return;
  const action = pendingHistoryAction;
  showHistoryConfirmation(null);
  setBusy(true);
  try {
    await apiFetch(`${SETTINGS_MARKER}/History/${action}`, { method: 'POST', body: JSON.stringify({ Confirm: true }) });
    showBanner('Important', 'Notification history updated', []);
  } catch (error) {
    handleAuthOrError(error);
  } finally {
    setBusy(false);
    document.getElementById(`history-${action}`).focus();
  }
}

async function saveConfiguration(event) {
  event.preventDefault();
  if (state.busy || !state.configId) return;
  clearBanner();
  clearBatchingFieldErrors();
  const behaviourChanged = behaviourDirty();
  if (state.settingsDirty && !validateBatchingInputs()) return;
  setBusy(true);
  try {
    if (behaviourChanged && !state.settingsDirty) {
      const saved = await apiFetch(BEHAVIOUR_PATH, { method: 'PUT', body: JSON.stringify(readBehaviour()) });
      state.loadedConfig.NotificationBehaviour = saved.NotificationBehaviour;
      applyBehaviour(saved.NotificationBehaviour);
      showBanner('Important', 'Settings saved', saved.RestartRequired
        ? ['Restart Shoko to apply the history storage setting.'] : []);
      return;
    }

    const payload = buildPayload();
    if (behaviourChanged) {
      payload.NotificationBehaviour = readBehaviour();
    } else if (state.loadedConfig.NotificationBehaviour) {
      payload.NotificationBehaviour = state.loadedConfig.NotificationBehaviour;
    }
    const result = await apiFetch(`/Configuration/${encodeURIComponent(state.configId)}`, {
      method: 'PUT',
      body: JSON.stringify(payload)
    });
    const ok = await renderActionResult(result, 'Settings saved.');
    if (ok && !(result && result.Refresh)) {
      await discoverAndLoad(true);
    }
  } catch (error) {
    const lines = formatValidationErrors(error.data?.Errors);
    if (lines.length > 0) showBanner('Danger', 'Validation failed', lines);
    else handleAuthOrError(error);
  } finally {
    setBusy(false);
  }
}

/** Runs a configuration action; resolves true only when the request completed and the server did not report failure. */
async function invokeAction(actionName, bodyPayload, fallbackSuccess) {
  if (state.busy || !state.configId) return false;
  clearBanner();
  setBusy(true);
  let completed = false;
  try {
    const query = `actionName=${encodeURIComponent(actionName)}`;
    const result = await apiFetch(`/Configuration/${encodeURIComponent(state.configId)}/PerformAction?${query}`, {
      method: 'POST',
      body: JSON.stringify(bodyPayload)
    });
    completed = await renderActionResult(result, fallbackSuccess);
  } catch (err) {
    handleAuthOrError(err);
  } finally {
    setBusy(false);
  }
  return completed;
}

// ---- Tabs -------------------------------------------------------------------------------------------------

function renderActiveTab() {
  const onSettings = state.activeTab === 'settings';
  els.settingsForm.classList.toggle('hidden', !onSettings);
  // The editor needs a loaded draft, so it stays hidden after a failed load.
  els.templatesPanel.classList.toggle('hidden', onSettings || !state.templates.loaded);
  els.tabSettingsBtn.setAttribute('aria-selected', String(onSettings));
  els.tabTemplatesBtn.setAttribute('aria-selected', String(!onSettings));
}

/** Switches tab without touching drafts; templates are fetched lazily on first visit. */
function selectTab(tab) {
  if (state.busy) return;
  state.activeTab = tab;
  renderActiveTab();
  if (tab === 'templates' && !state.templates.loaded) loadTemplates();
}

// ---- Template model ---------------------------------------------------------------------------------------

function wireEvents() {
  // A toast's countdown pauses while the pointer rests on it, as its countdown bar does.
  els.statusBanner.addEventListener('mouseenter', () => {
    if (!toastTimer) return;
    clearTimeout(toastTimer);
    toastTimer = 0;
    toastRemaining -= Date.now() - toastStarted;
  });
  els.statusBanner.addEventListener('mouseleave', () => {
    if (toastTimer || toastRemaining <= 0) return;
    startToastTimer(toastRemaining);
  });

  els.tabSettingsBtn.addEventListener('click', () => selectTab('settings'));
  els.tabTemplatesBtn.addEventListener('click', () => selectTab('templates'));

  wireTemplateEvents();

  els.authForm.addEventListener('submit', async (event) => {
    event.preventDefault();
    const key = els.authKeyInput.value.trim();
    if (!key) {
      showBanner('Warning', null, ['Please enter an administrator API key.']);
      return;
    }
    state.apiKey = key;
    els.authKeyInput.value = '';
    await discoverAndLoad();
  });

  els.webhookUrl.addEventListener('input', () => {
    if (els.webhookUrl.value.length > 0) state.webhook.cleared = false;
    updateWebhookControls();
    updateDirtyState();
  });

  els.webhookRevealBtn.addEventListener('click', () => {
    const showing = els.webhookUrl.type === 'text';
    els.webhookUrl.type = showing ? 'password' : 'text';
    els.webhookRevealBtn.textContent = showing ? 'Show' : 'Hide';
    els.webhookRevealBtn.setAttribute('aria-pressed', showing ? 'false' : 'true');
  });

  els.webhookClearBtn.addEventListener('click', () => {
    if (els.webhookUrl.value.length > 0) {
      els.webhookUrl.value = '';
      state.webhook.cleared = true;
    } else {
      state.webhook.cleared = !state.webhook.cleared;
    }
    updateWebhookControls();
    updateDirtyState();
  });

  // The preview shows the sender name and avatar, so it follows them as well as the instance name.
  els.senderName.addEventListener('input', () => {
    updateDirtyState();
    renderPreview();
  });
  els.avatarUrl.addEventListener('input', () => {
    updateDirtyState();
    renderPreview();
  });
  els.webUiBaseUrl.addEventListener('input', updateDirtyState);
  els.instanceName.addEventListener('input', () => {
    updateDirtyState();
    renderPreview();
  });
  els.batchingEnabled.addEventListener('change', () => {
    syncBatchingDetail();
    updateDirtyState();
  });
  for (const field of BATCHING_FIELDS) {
    field.input.addEventListener('input', updateDirtyState);
  }

  els.discardBtn.addEventListener('click', () => {
    if (!state.loadedConfig) return;
    clearBanner();
    applyConfigToForm(state.loadedConfig);
  });

  for (const { input } of BEHAVIOUR_FIELDS) {
    input.addEventListener('input', updateDirtyState);
    input.addEventListener('change', updateDirtyState);
  }
  for (const action of Object.keys(HISTORY_MESSAGES)) {
    document.getElementById(`history-${action}`).addEventListener('click', () => showHistoryConfirmation(action));
  }
  document.getElementById('history-cancel').addEventListener('click', () => {
    const action = pendingHistoryAction;
    showHistoryConfirmation(null);
    if (action) document.getElementById(`history-${action}`).focus();
  });
  document.getElementById('history-confirm').addEventListener('click', confirmHistory);

  els.settingsForm.addEventListener('submit', saveConfiguration);

  els.testWebhookBtn.addEventListener('click', () => {
    if (state.busy) return;
    clearBanner();
    clearBatchingFieldErrors();
    if (!validateBatchingInputs()) return;
    invokeAction('TestWebhook', buildPayload(), 'Test notification sent.');
  });

  els.resetTemplatesBtn.addEventListener('click', () => {
    els.resetConfirmBox.classList.remove('hidden');
    els.resetCancelBtn.focus();
  });

  els.resetCancelBtn.addEventListener('click', () => {
    els.resetConfirmBox.classList.add('hidden');
    els.resetTemplatesBtn.focus();
  });

  els.resetConfirmBtn.addEventListener('click', async () => {
    els.resetConfirmBox.classList.add('hidden');
    const completed = await invokeAction('ResetTemplates', {}, 'Notification templates reset to defaults.');
    if (completed) await loadTemplates(true);
  });
}

window.tjkEmbedInShoko();
renderEventToggles();
populateCardSelect();
renderTokenChips();
wireEvents();

state.apiKey = resolveStoredApiKey();
if (state.apiKey) {
  discoverAndLoad();
} else {
  els.authPanel.classList.remove('hidden');
}
