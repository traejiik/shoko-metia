const PLUGIN_ID = '8b48c06b-a6cb-40bf-a5d7-05ebb9ec0deb';
const SECRET_SENTINEL_PREFIX = '***SECRET-UNCHANGED';
const SETTINGS_MARKER = '/Plugin/Metia/Settings';
const WHOLE_NUMBER_PATTERN = /^\d+$/;
const MAX_INT32 = 2147483647;
const EVENT_DEFINITIONS = [
  { key: 'ReleaseSaved', label: 'Episode Matched (Release Saved)', desc: 'Notify when a video file is matched to an episode release.' },
  { key: 'MappingFailed', label: 'Manual Interaction Needed (Mapping Failed)', desc: 'Notify when automatic release matching fails without being cancelled.' },
  { key: 'VideoFileDetected', label: 'Video File Detected', desc: 'Notify when a new video file is detected on disk.' },
  { key: 'VideoFileHashed', label: 'Video File Hashed', desc: 'Notify when a new video file finishes hashing.' },
  { key: 'VideoFileRelocated', label: 'Video File Relocated', desc: 'Notify when a video file is moved or renamed.' },
  { key: 'VideoFileDeleted', label: 'Video File Deleted', desc: 'Notify when a video file is deleted.' },
  { key: 'SeriesAdded', label: 'Series Added', desc: 'Notify when a new series is added to the library.' },
  { key: 'ReleaseDeleted', label: 'Release Deleted', desc: 'Notify when a matched release is removed from a video file.' },
  { key: 'SeriesRemoved', label: 'Series Removed', desc: 'Notify when a series is removed from the library.' }
];
const THEME_VARS = [
  '--panel-background',
  '--panel-background-alt',
  '--panel-border',
  '--panel-text',
  '--panel-text-primary',
  '--panel-text-important',
  '--panel-text-warning',
  '--panel-text-danger',
  '--panel-input',
  '--panel-toggle-background',
  '--panel-toggle-background-alt',
  '--panel-toggle-background-hover',
  '--panel-toggle-text',
  '--panel-toggle-text-alt',
  '--button-primary',
  '--button-primary-border',
  '--button-primary-hover',
  '--button-primary-text',
  '--button-secondary',
  '--button-secondary-border',
  '--button-secondary-hover',
  '--button-secondary-text',
  '--button-danger',
  '--button-danger-border',
  '--button-danger-hover',
  '--button-danger-text'
];

const els = {
  dirtyBadge: document.getElementById('dirty-badge'),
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

/**
 * Follows the Shoko Web UI theme around this page: its colour variables, its colour scheme (so a light theme gets
 * light native controls) and its font. Shoko puts the theme's class on <body> beside `theme-shoko-gray`, so a
 * custom theme that leaves a variable out still resolves to the Shoko Gray value here, as it does in Shoko.
 */
function inheritParentTheme() {
  if (window.parent === window) return;
  document.body.classList.add('embedded');
  let parentDoc;
  try {
    parentDoc = window.parent.document;
  } catch (_) {
    return; // Cross-origin or restricted parent access keeps the built-in theme-shoko-gray variables.
  }
  applyParentTheme(parentDoc);
  copyParentFonts(parentDoc);
  watchParentTheme(parentDoc);
}

function findThemeSource(parentDoc) {
  const body = parentDoc.body;
  if (body && /(^|\s)theme-/.test(body.className || '')) return body;
  return parentDoc.querySelector('[class*="theme-"]') || body || parentDoc.documentElement || null;
}

function applyParentTheme(parentDoc) {
  try {
    const themeSource = findThemeSource(parentDoc);
    if (!themeSource) return;
    const styles = window.parent.getComputedStyle(themeSource);
    const rootStyle = document.documentElement.style;
    for (const name of THEME_VARS) {
      const val = styles.getPropertyValue(name).trim();
      // Clearing a value the new theme lacks lets the built-in default show instead of the old theme's colour.
      if (val) rootStyle.setProperty(name, val);
      else rootStyle.removeProperty(name);
    }
    const scheme = styles.getPropertyValue('color-scheme').trim();
    if (scheme && scheme !== 'normal') rootStyle.setProperty('color-scheme', scheme);
    const font = window.parent.getComputedStyle(parentDoc.body || themeSource).getPropertyValue('font-family').trim();
    if (font) rootStyle.setProperty('--shoko-font', font);
  } catch (_) {
    // A parent that cannot be read keeps the last applied, or built-in, theme.
  }
}

/** Re-applies the theme when Shoko changes it: the body class for the pick, the theme stylesheet for its contents. */
function watchParentTheme(parentDoc) {
  if (typeof MutationObserver !== 'function' || !parentDoc.body) return;
  const reapply = () => applyParentTheme(parentDoc);
  const observer = new MutationObserver(reapply);
  observer.observe(parentDoc.body, { attributes: true, attributeFilter: ['class'] });
  const themeLink = parentDoc.getElementById('theme-css');
  if (themeLink) {
    observer.observe(themeLink, { attributes: true, attributeFilter: ['href'] });
    themeLink.addEventListener('load', reapply);
  }
}

/**
 * Fonts do not cross into an iframe, so the parent's @font-face rules for the families its body uses are copied
 * here, with their URLs made absolute against the stylesheet that declared them.
 */
function copyParentFonts(parentDoc) {
  try {
    const font = window.parent.getComputedStyle(parentDoc.body).getPropertyValue('font-family');
    const families = new Set(font.split(',').map(name => name.trim().replace(/^["']|["']$/g, '').toLowerCase()));
    const rules = [];
    for (const sheet of Array.from(parentDoc.styleSheets || [])) {
      let sheetRules;
      try {
        sheetRules = sheet.cssRules;
      } catch (_) {
        continue; // Cross-origin stylesheets cannot be read.
      }
      const base = sheet.href || parentDoc.baseURI;
      for (const rule of Array.from(sheetRules || [])) {
        if (!rule.cssText.startsWith('@font-face')) continue;
        const family = (rule.style.getPropertyValue('font-family') || '').trim().replace(/^["']|["']$/g, '').toLowerCase();
        if (!families.has(family)) continue;
        rules.push(rule.cssText.replace(/url\((["']?)([^"')]+)\1\)/g, (_, quote, url) => `url("${new URL(url, base).href}")`));
      }
    }
    if (rules.length === 0) return;
    const style = document.createElement('style');
    style.id = 'shoko-fonts';
    style.textContent = rules.join('\n');
    document.head.append(style);
  } catch (_) {
    // Without the parent's fonts the page keeps its system font stack.
  }
}

function setupIframeAutoResize() {
  if (window.parent === window) return;
  try {
    const frame = window.frameElement;
    const mainEl = document.querySelector('main.container');
    if (!frame || !mainEl) return;

    document.documentElement.classList.add('embedded-autoresize');

    let lastHeight = 0;
    let rafId = 0;

    const syncFrameHeight = () => {
      rafId = 0;
      const bodyStyle = window.getComputedStyle(document.body);
      const paddingTop = parseFloat(bodyStyle.paddingTop) || 0;
      const paddingBottom = parseFloat(bodyStyle.paddingBottom) || 0;
      const contentHeight = Math.ceil(mainEl.getBoundingClientRect().height + paddingTop + paddingBottom);

      if (contentHeight > 0 && contentHeight !== lastHeight) {
        lastHeight = contentHeight;
        frame.style.height = `${contentHeight}px`;
      }
    };

    const scheduleSync = () => {
      if (rafId) return;
      rafId = window.requestAnimationFrame(syncFrameHeight);
    };

    if (typeof ResizeObserver === 'function') {
      new ResizeObserver(scheduleSync).observe(mainEl);
    }
    window.addEventListener('resize', scheduleSync);
    syncFrameHeight();
  } catch (_) {
    // Cross-origin or restricted parent access retains default internal iframe scrolling.
  }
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
  const frag = document.createDocumentFragment();
  for (const def of EVENT_DEFINITIONS) {
    const label = document.createElement('label');
    label.className = 'toggle-item';
    label.htmlFor = `evt-${def.key}`;

    const meta = document.createElement('span');
    meta.className = 'toggle-meta';

    const name = document.createElement('span');
    name.className = 'toggle-name';
    name.textContent = def.label;

    const desc = document.createElement('span');
    desc.className = 'toggle-desc';
    desc.textContent = def.desc;

    meta.append(name, desc);

    const checkbox = document.createElement('input');
    checkbox.type = 'checkbox';
    checkbox.id = `evt-${def.key}`;
    checkbox.dataset.eventKey = def.key;
    checkbox.addEventListener('change', updateDirtyState);

    label.append(meta, checkbox);
    frag.appendChild(label);
  }
  els.eventsList.replaceChildren(frag);
}

function showBanner(theme, title, lines) {
  const normalized = String(theme || 'Primary').toLowerCase();
  const themeClass = ['important', 'warning', 'danger', 'primary'].includes(normalized)
    ? `theme-${normalized}`
    : 'theme-primary';

  els.statusBanner.className = `banner ${themeClass}`;
  els.statusBanner.replaceChildren();

  if (title) {
    const heading = document.createElement('div');
    heading.className = 'banner-title';
    heading.textContent = title;
    els.statusBanner.appendChild(heading);
  }

  if (Array.isArray(lines) && lines.length === 1 && !title) {
    const msg = document.createElement('div');
    msg.textContent = lines[0];
    els.statusBanner.appendChild(msg);
  } else if (Array.isArray(lines) && lines.length > 0) {
    const list = document.createElement('ul');
    list.className = 'banner-list';
    for (const line of lines) {
      const item = document.createElement('li');
      item.textContent = line;
      list.appendChild(item);
    }
    els.statusBanner.appendChild(list);
  }

  els.statusBanner.classList.remove('hidden');
}

function clearBanner() {
  els.statusBanner.className = 'banner hidden';
  els.statusBanner.replaceChildren();
}

function setBusy(busy) {
  state.busy = busy;
  const controls = [
    ...els.settingsForm.querySelectorAll('input, button'),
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
  refreshDirtyBadge();
  if (!state.busy) {
    els.saveBtn.disabled = !dirty;
    els.discardBtn.disabled = !dirty;
  }
}

function refreshDirtyBadge() {
  els.dirtyBadge.classList.toggle('hidden', !(state.settingsDirty || isTemplatesDirty()));
}

function applyConfigToForm(config) {
  state.loadedConfig = config;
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

async function saveConfiguration(event) {
  event.preventDefault();
  if (state.busy || !state.configId) return;
  clearBanner();
  clearBatchingFieldErrors();
  if (!validateBatchingInputs()) return;
  setBusy(true);
  try {
    const payload = buildPayload();
    const result = await apiFetch(`/Configuration/${encodeURIComponent(state.configId)}`, {
      method: 'PUT',
      body: JSON.stringify(payload)
    });
    const ok = await renderActionResult(result, 'Settings saved.');
    if (ok && !(result && result.Refresh)) {
      await discoverAndLoad(true);
    }
  } catch (err) {
    handleAuthOrError(err);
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
  els.batchingEnabled.addEventListener('change', updateDirtyState);
  for (const field of BATCHING_FIELDS) {
    field.input.addEventListener('input', updateDirtyState);
  }

  els.discardBtn.addEventListener('click', () => {
    if (!state.loadedConfig) return;
    clearBanner();
    applyConfigToForm(state.loadedConfig);
  });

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

inheritParentTheme();
setupIframeAutoResize();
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
