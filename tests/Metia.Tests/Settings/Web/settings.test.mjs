import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const settingsHtmlPath = path.resolve(__dirname, '../../../../src/Metia/Settings/Web/settings.html');
const settingsHtml = fs.readFileSync(settingsHtmlPath, 'utf8').replace(/\/\* @([\w.-]+) \*\//g, (_, file) =>
  fs.readFileSync(path.join(path.dirname(settingsHtmlPath), file), 'utf8'));

function extractScriptSource(html) {
  const match = html.match(/<script>([\s\S]*?)<\/script>/i);
  assert.ok(match, 'settings.html must contain an inline <script> block');
  return match[1];
}

function createClassList(initial = []) {
  const set = new Set(initial);
  return {
    add: (...tokens) => tokens.forEach(t => set.add(t)),
    remove: (...tokens) => tokens.forEach(t => set.delete(t)),
    toggle: (token, force) => {
      if (force === undefined) {
        if (set.has(token)) {
          set.delete(token);
          return false;
        }
        set.add(token);
        return true;
      }
      if (force) set.add(token);
      else set.delete(token);
      return Boolean(force);
    },
    contains: token => set.has(token),
  };
}

/** Inline style stand-in that remembers custom properties, so theme tests can read what the page set. */
function createStyle() {
  const properties = new Map();
  return {
    properties,
    setProperty: (name, value) => properties.set(name, value),
    removeProperty: name => properties.delete(name),
    getPropertyValue: name => properties.get(name) ?? '',
  };
}

function createMockElement(tagName, id = '', byIdMap) {
  const listeners = new Map();
  const attributes = new Map();
  const children = [];

  const el = {
    tagName: tagName.toUpperCase(),
    id,
    type: 'text',
    value: '',
    checked: false,
    disabled: false,
    placeholder: '',
    htmlFor: '',
    textContent: '',
    selectionStart: null,
    selectionEnd: null,
    dataset: {},
    style: createStyle(),
    classList: createClassList(),
    children,
    set className(val) {
      el.classList = createClassList(String(val).split(/\s+/).filter(Boolean));
    },
    get className() {
      return '';
    },
    appendChild(node) {
      el.append(node);
      return node;
    },
    append(...nodes) {
      for (const node of nodes) {
        if (node && Array.isArray(node.children) && node.isFragment) {
          children.push(...node.children);
        } else {
          children.push(node);
        }
      }
    },
    replaceChildren(...nodes) {
      // Mirror the DOM: detached nodes can no longer be found by id.
      const unregister = node => {
        if (!node || typeof node !== 'object') return;
        if (node.id && byIdMap && byIdMap.get(node.id) === node) byIdMap.delete(node.id);
        if (Array.isArray(node.children)) node.children.forEach(unregister);
      };
      children.forEach(unregister);
      children.length = 0;
      el.append(...nodes);
    },
    querySelectorAll(selector) {
      const wanted = ['input', 'button', 'textarea', 'select'].filter(tag => selector.includes(tag));
      const result = [];
      const visit = node => {
        if (!node || typeof node !== 'object') return;
        const tag = (node.tagName || '').toLowerCase();
        if (wanted.includes(tag)) {
          result.push(node);
        }
        if (Array.isArray(node.children)) {
          node.children.forEach(visit);
        }
      };
      visit(el);
      return result;
    },
    addEventListener(type, fn) {
      if (!listeners.has(type)) listeners.set(type, []);
      listeners.get(type).push(fn);
    },
    dispatchEvent(event) {
      event.target ??= el;
      event.preventDefault ??= () => {};
      for (const fn of listeners.get(event.type) || []) {
        fn(event);
      }
    },
    click() {
      el.dispatchEvent({ type: 'click' });
    },
    focus() {
      el.focused = true;
      el.dispatchEvent({ type: 'focus' });
    },
    setSelectionRange(start, end) {
      el.selectionStart = start;
      el.selectionEnd = end;
    },
    setAttribute(name, val) {
      attributes.set(name, String(val));
    },
    getAttribute(name) {
      return attributes.get(name) ?? null;
    },
    getBoundingClientRect() {
      return { height: 640 };
    },
  };

  if (id && byIdMap) {
    byIdMap.set(id, el);
  }
  return el;
}

function createHarness({
  pathname = '/api/v3/Plugin/Metia/Settings',
  sessionApiKey = 'admin-key-123',
  localApiKey = '',
  embedded = true,
  navigator = {},
  parentWindow = null,
  MutationObserver = undefined,
  frameElement: frameOverride = null,
  fetchHandler,
} = {}) {
  const byId = new Map();
  const knownIds = [
    ['dirty-badge', 'span', ['metia-chip', 'hidden']],
    ['status-banner', 'div', ['metia-toast', 'hidden']],
    ['auth-panel', 'section', ['metia-panel', 'hidden']],
    ['auth-form', 'form', ['metia-input-row']],
    ['auth-key-input', 'input', []],
    ['auth-submit-btn', 'button', ['metia-button']],
    ['tab-bar', 'nav', ['metia-tabs', 'hidden']],
    ['tab-settings-btn', 'button', ['metia-tab']],
    ['tab-templates-btn', 'button', ['metia-tab']],
    ['settings-form', 'form', ['metia-stack', 'hidden']],
    ['settings-save-bar', 'div', ['metia-save-bar', 'hidden']],
    ['webhook-url', 'input', []],
    ['webhook-reveal-btn', 'button', ['metia-button', 'hidden']],
    ['webhook-clear-btn', 'button', ['metia-button', 'hidden']],
    ['webui-base-url', 'input', []],
    ['sender-name', 'input', []],
    ['avatar-url', 'input', []],
    ['instance-name', 'input', []],
    ['events-list', 'div', ['event-groups']],
    ['batching-enabled', 'input', []],
    ['batching-detail', 'div', ['metia-detail', 'hidden']],
    ['batching-window', 'input', []],
    ['batching-window-error', 'p', ['metia-status', 'hidden']],
    ['batching-maxwait', 'input', []],
    ['batching-maxwait-error', 'p', ['metia-status', 'hidden']],
    ['batching-minsize', 'input', []],
    ['batching-minsize-error', 'p', ['metia-status', 'hidden']],
    ['test-webhook-btn', 'button', ['metia-button']],
    ['discard-btn', 'button', ['metia-button']],
    ['save-btn', 'button', ['metia-button']],
    ['templates-panel', 'section', ['metia-stack', 'hidden']],
    ['templates-save-bar', 'div', ['metia-save-bar', 'hidden']],
    ['template-card-select', 'select', []],
    ['template-mode-visual-btn', 'button', ['btn-secondary']],
    ['template-mode-raw-btn', 'button', ['btn-secondary']],
    ['template-visual-editor', 'div', []],
    ['template-title', 'input', []],
    ['template-description', 'textarea', []],
    ['template-color-picker', 'input', []],
    ['template-color-text', 'input', []],
    ['template-show-poster', 'input', []],
    ['template-show-backdrop', 'input', []],
    ['template-artwork-note', 'p', ['metia-help', 'hidden']],
    ['template-fields-list', 'div', []],
    ['template-add-field-btn', 'button', ['metia-button']],
    ['template-field-count', 'span', []],
    ['template-raw-editor', 'div', ['hidden']],
    ['template-raw-label', 'label', []],
    ['template-raw-json', 'textarea', []],
    ['template-raw-error', 'p', ['metia-status', 'hidden']],
    ['token-drawer', 'details', []],
    ['token-groups', 'div', []],
    ['preview-source-field', 'div', ['hidden']],
    ['preview-source', 'select', []],
    ['embed-preview', 'div', []],
    ['reset-confirm-box', 'div', ['metia-detail', 'hidden']],
    ['reset-cancel-btn', 'button', ['metia-button']],
    ['reset-confirm-btn', 'button', ['metia-button']],
    ['reset-templates-btn', 'button', ['metia-button']],
    ['templates-discard-btn', 'button', ['metia-button']],
    ['templates-save-btn', 'button', ['metia-button']],
  ];

  for (const match of settingsHtml.matchAll(/<(\w+)[^>]*\bid="((?:behaviour|history)-[^"]+)"[^>]*>/g)) {
    knownIds.push([match[2], match[1], match[0].includes('hidden') ? ['hidden'] : []]);
  }

  const checkboxIds = ['batching-enabled', 'template-show-poster', 'template-show-backdrop'];
  const initiallyDisabledIds = ['save-btn', 'discard-btn', 'templates-save-btn', 'templates-discard-btn'];

  for (const [id, tag, classes] of knownIds) {
    const el = createMockElement(tag, id, byId);
    el.classList = createClassList(classes);
    if (initiallyDisabledIds.includes(id)) {
      el.disabled = true;
    }
    if (id === 'webhook-url' || id === 'auth-key-input') {
      el.type = 'password';
    }
    if (checkboxIds.includes(id)) {
      el.type = 'checkbox';
    }
    if (id === 'template-color-picker') {
      el.type = 'color';
    }
  }

  byId.get('tab-bar').append(byId.get('tab-settings-btn'), byId.get('tab-templates-btn'));

  const form = byId.get('settings-form');
  form.append(
    byId.get('webhook-url'),
    byId.get('webhook-reveal-btn'),
    byId.get('webhook-clear-btn'),
    byId.get('webui-base-url'),
    byId.get('instance-name'),
    byId.get('events-list'),
    byId.get('batching-enabled'),
    byId.get('batching-window'),
    byId.get('batching-maxwait'),
    byId.get('batching-minsize'),
    byId.get('test-webhook-btn'),
    byId.get('discard-btn'),
    byId.get('save-btn'),
  );

  byId.get('templates-panel').append(
    byId.get('template-card-select'),
    byId.get('template-mode-visual-btn'),
    byId.get('template-mode-raw-btn'),
    byId.get('template-title'),
    byId.get('template-description'),
    byId.get('template-color-picker'),
    byId.get('template-color-text'),
    byId.get('template-show-poster'),
    byId.get('template-show-backdrop'),
    byId.get('template-fields-list'),
    byId.get('template-add-field-btn'),
    byId.get('template-raw-json'),
    byId.get('token-groups'),
    byId.get('reset-cancel-btn'),
    byId.get('reset-confirm-btn'),
    byId.get('reset-templates-btn'),
    byId.get('templates-discard-btn'),
    byId.get('templates-save-btn'),
  );

  const mainEl = createMockElement('main', '', byId);
  mainEl.getBoundingClientRect = () => ({ height: 680 });

  const documentElement = createMockElement('html', '', null);
  const body = createMockElement('body', '', null);
  const frameElement = embedded ? frameOverride ?? { style: {} } : null;

  const document = {
    documentElement,
    body,
    getElementById: id => byId.get(id) ?? null,
    querySelector: selector => (selector === 'main.metia' ? mainEl : null),
    createElement: tag => {
      const node = createMockElement(tag, '', byId);
      let assignedId = '';
      Object.defineProperty(node, 'id', {
        get: () => assignedId,
        set: val => {
          assignedId = val;
          if (val) byId.set(val, node);
        },
      });
      return node;
    },
    createDocumentFragment: () => ({
      isFragment: true,
      children: [],
      append(...n) { this.children.push(...n); },
      appendChild(n) { this.children.push(n); return n; },
    }),
  };

  const requests = [];
  const fetch = async (url, options = {}) => {
    requests.push({ url, options });
    return fetchHandler(url, options);
  };

  // Fake timers: tests fire scheduled callbacks explicitly instead of waiting in real time.
  const timers = [];

  const sandbox = {
    console,
    Headers,
    Error,
    JSON,
    Math,
    Array,
    Object,
    String,
    Boolean,
    Number,
    RegExp,
    Map,
    Set,
    Promise,
    Event: class {
      constructor(type, init = {}) {
        this.type = type;
        this.bubbles = Boolean(init.bubbles);
      }
    },
    navigator,
    setTimeout: (callback, delayMs) => {
      timers.push({ callback, delayMs });
      return timers.length;
    },
    clearTimeout() {},
    encodeURIComponent,
    parseFloat,
    document,
    location: { pathname },
    frameElement,
    sessionStorage: {
      getItem: key => (key === 'state' && sessionApiKey ? JSON.stringify({ apiSession: { apikey: sessionApiKey } }) : null),
    },
    localStorage: {
      getItem: key => (key === 'apiSession' && localApiKey ? JSON.stringify({ apikey: localApiKey }) : null),
    },
    fetch,
    getComputedStyle: () => ({
      paddingTop: '24px',
      paddingBottom: '24px',
      getPropertyValue: () => '',
    }),
    requestAnimationFrame: cb => {
      cb();
      return 1;
    },
    addEventListener() {},
    ResizeObserver: class {
      observe() {}
    },
  };

  sandbox.window = sandbox;
  if (MutationObserver) sandbox.MutationObserver = MutationObserver;
  sandbox.parent = embedded
    ? parentWindow ?? { document: { querySelector: () => null }, getComputedStyle: () => ({ getPropertyValue: () => '' }) }
    : sandbox;

  const script = new vm.Script(extractScriptSource(settingsHtml), { filename: 'settings.html' });
  vm.createContext(sandbox);
  script.runInContext(sandbox);

  return {
    byId,
    documentElement,
    body,
    frameElement,
    requests,
    timers,
    flush: () => new Promise(resolve => setTimeout(resolve, 0)),
  };
}

function jsonResponse(body, status = 200) {
  return {
    status,
    ok: status >= 200 && status < 300,
    text: async () => (body === undefined ? '' : JSON.stringify(body)),
  };
}

const CONFIG_ID = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
const TEMPLATES_PATH = '/api/v3/Plugin/Metia/Templates';
const CARD_KEYS = ['EpisodeMatched', 'MovieMatched', 'EpisodesBatched', 'SeriesAdded', 'ManualInteractionNeeded'];

function defaultConfig() {
  return {
    DiscordWebhookUrl: null,
    ShokoWebUiBaseUrl: null,
    InstanceName: 'Home Shoko',
    EnabledEvents: { ReleaseSaved: true },
    Batching: { Enabled: false, WindowSeconds: 30, MaxWaitSeconds: 120, MinimumBatchSize: 2 },
  };
}

function templateField(name, value, inline) {
  return { Name: name, Value: value, Inline: inline };
}

function mediaMatchedTemplate(overviewToken) {
  return {
    Title: '{embed.title}',
    Description: '{embed.status}',
    Color: '#57F287',
    ShowPoster: true,
    ShowBackdrop: true,
    Fields: [
      templateField('Overview', overviewToken, false),
      templateField('Rating', '{series.rating}', true),
      templateField('Genres', '{series.genres}', true),
      templateField('Quality', '{media.quality}', true),
      templateField('Codecs', '{media.codecs}', true),
      templateField('Group', '{release.group}', true),
      templateField('Size', '{file.size}', true),
      templateField('Languages', '{media.languages}', true),
      templateField('Subtitles', '{media.subtitles}', true),
      templateField('Links', '{links}', false),
      templateField('Release', '{release.code_block}', false),
    ],
  };
}

/** Realistic GET /Templates payload; SeriesAdded is customised so it differs from Defaults. */
function templatesResponse() {
  const defaults = {
    EpisodeMatched: mediaMatchedTemplate('{episode.overview}'),
    MovieMatched: mediaMatchedTemplate('{series.overview}'),
    EpisodesBatched: {
      Title: '{batch.title}',
      Description: '{embed.status}',
      Color: '#57F287',
      ShowPoster: true,
      ShowBackdrop: true,
      Fields: [
        templateField('Overview', '{series.overview}', false),
        templateField('Episodes', '{batch.episodes}', true),
        templateField('Total Size', '{batch.total_size}', true),
        templateField('Quality', '{batch.qualities}', true),
        templateField('Groups', '{batch.groups}', true),
        templateField('Links', '{links}', false),
      ],
    },
    SeriesAdded: {
      Title: '{embed.title}',
      Description: '{embed.status}',
      Color: '#57F287',
      ShowPoster: true,
      ShowBackdrop: true,
      Fields: [
        templateField('Overview', '{series.overview}', false),
        templateField('Rating', '{series.rating}', true),
        templateField('Genres', '{series.genres}', true),
        templateField('Type', '{series.type}', true),
        templateField('Links', '{links}', false),
      ],
    },
    ManualInteractionNeeded: {
      Title: '{embed.title}',
      Description: '{embed.status}',
      Color: '#E67E22',
      ShowPoster: false,
      ShowBackdrop: false,
      Fields: [
        templateField('Reason', '{error.message}', false),
        templateField('Quality', '{media.quality}', true),
        templateField('Codecs', '{media.codecs}', true),
        templateField('Size', '{file.size}', true),
        templateField('Languages', '{media.languages}', true),
        templateField('Subtitles', '{media.subtitles}', true),
        templateField('Download', '{release.code_block}', false),
      ],
    },
  };

  const templates = JSON.parse(JSON.stringify(defaults));
  templates.SeriesAdded.Title = 'Added: {series.title}';

  const episodeTokens = {
    'embed.title': "Frieren: Beyond Journey's End (2023)",
    'embed.status': 'Episode Matched',
    'embed.url': 'https://shoko.example.com/webui/collection/series/42',
    'series.title': 'Frieren',
    'series.rating': '9.3',
    'series.genres': 'Adventure, Drama, Fantasy',
    'series.overview': 'An elven mage looks back on her journey.',
    'episode.overview': 'Frieren recalls the hero party.',
    'media.quality': 'BluRay-1080p',
    'media.hdr': null,
    'media.codecs': 'HEVC / AAC',
    'media.languages': 'Japanese',
    'media.subtitles': 'English',
    'release.group': 'SubsPlease',
    'release.code_block': '```Frieren - 01.mkv```',
    'file.size': '1.4 GB',
    links: '[AniDB](https://anidb.net/anime/17617)',
  };

  return {
    Templates: templates,
    Defaults: defaults,
    SampleTokens: {
      EpisodeMatched: episodeTokens,
      MovieMatched: { ...episodeTokens, 'embed.title': 'Suzume (2022)', 'embed.url': null },
      EpisodesBatched: {
        'embed.title': "Frieren: Beyond Journey's End (2023)",
        'embed.status': '12 Episodes Matched',
        'batch.title': "Frieren: Beyond Journey's End",
        'batch.episodes': 'E01-E12',
        'batch.total_size': '16.8 GB',
        'batch.qualities': 'BluRay-1080p',
        'batch.groups': 'SubsPlease',
        'series.title': 'Frieren',
        links: '[AniDB](https://anidb.net/anime/17617)',
      },
      SeriesAdded: {
        'embed.title': 'Frieren (2023)',
        'embed.status': 'Series Added',
        'series.title': 'Frieren',
        'series.type': 'TV Series',
        'series.rating': '9.3',
      },
      ManualInteractionNeeded: {
        'embed.title': 'Frieren - 01.mkv',
        'embed.status': 'Manual Interaction Needed',
        'error.message': 'No matching release was found.',
        'media.quality': 'WEB-1080p',
      },
    },
  };
}

/**
 * Harness whose fetch serves the Configuration and Templates endpoints; each endpoint can be overridden per test.
 */
function createAppHarness({
  config = defaultConfig(),
  onConfigPut,
  onTemplatesGet,
  onTemplatesPut,
  onPerformAction,
  onBehaviourPut,
  onHistoryAction,
  ...harnessOptions
} = {}) {
  const fetchHandler = (url, options) => {
    const method = options.method || 'GET';
    if (url.includes('/Configuration?pluginID=')) return jsonResponse([{ ID: CONFIG_ID }]);
    if (url.includes('/PerformAction')) return onPerformAction ? onPerformAction(url, options) : jsonResponse({});
    if (url.includes(`/Configuration/${CONFIG_ID}`)) {
      if (method === 'PUT') return onConfigPut ? onConfigPut(JSON.parse(options.body)) : jsonResponse({});
      return jsonResponse(config);
    }
    if (url.endsWith('/Settings/Behaviour')) return onBehaviourPut(JSON.parse(options.body));
    if (url.includes('/Settings/History/')) return onHistoryAction(url, JSON.parse(options.body));
    if (url.endsWith('/Plugin/Metia/Templates')) {
      if (method === 'PUT') {
        const body = JSON.parse(options.body);
        return onTemplatesPut ? onTemplatesPut(body) : jsonResponse({ Templates: body });
      }
      return onTemplatesGet ? onTemplatesGet() : jsonResponse(templatesResponse());
    }
    throw new Error(`Unexpected request: ${method} ${url}`);
  };
  return createHarness({ ...harnessOptions, fetchHandler });
}

function fireInput(element, value) {
  element.value = value;
  element.dispatchEvent({ type: 'input' });
}

/** The toast's title and lines, in order. Its close button and progress bar carry no text. */
function bannerLines(byId) {
  const text = byId.get('status-banner').children.find(child => child.classList.contains('metia-toast-text'));
  if (!text) return [];
  return text.children.flatMap(child => (child.tagName === 'UL' ? child.children.map(li => li.textContent) : [child.textContent]));
}

test('settings.html script parses without syntax errors', () => {
  const source = extractScriptSource(settingsHtml);
  assert.doesNotThrow(() => new vm.Script(source, { filename: 'settings.html' }));
});

test('deriveApiBase supports root and reverse-proxy subpaths', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const urls = [];
  const harness = createHarness({
    pathname: '/shoko/api/v3/Plugin/Metia/Settings',
    fetchHandler: url => {
      urls.push(url);
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: null,
        ShokoWebUiBaseUrl: null,
        InstanceName: null,
        EnabledEvents: { ReleaseSaved: true },
      });
    },
  });

  await harness.flush();

  assert.equal(
    urls[0],
    '/shoko/api/v3/Configuration?pluginID=8b48c06b-a6cb-40bf-a5d7-05ebb9ec0deb&hidden=true',
  );
  assert.equal(urls[1], `/shoko/api/v3/Configuration/${configId}`);
});

test('masked webhook sentinel is preserved on save, toggled via Clear, and reset on Discard', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const savedPayloads = [];
  const sentinel = '***SECRET-UNCHANGED:abc123***';

  const harness = createHarness({
    fetchHandler: (url, options) => {
      if (url.endsWith(`/Configuration/${configId}`) && options.method === 'PUT') {
        savedPayloads.push(JSON.parse(options.body));
        return jsonResponse({ Refresh: false });
      }
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: sentinel,
        ShokoWebUiBaseUrl: 'http://10.0.0.32:8111',
        InstanceName: 'Home Shoko',
        EnabledEvents: { ReleaseSaved: true, MappingFailed: true },
      });
    },
  });

  await harness.flush();

  const { byId } = harness;
  assert.equal(byId.get('webhook-url').value, '');
  assert.equal(byId.get('webhook-clear-btn').classList.contains('hidden'), false);
  assert.equal(byId.get('save-btn').disabled, true);
  assert.equal(byId.get('discard-btn').disabled, true);

  // Edit another field and save -> sentinel must still be sent intact.
  fireInput(byId.get('sender-name'), 'Notifier');
  fireInput(byId.get('avatar-url'), 'https://example.org/icon.png');
  byId.get('instance-name').value = 'Updated Shoko';
  byId.get('instance-name').dispatchEvent({ type: 'input' });
  assert.equal(byId.get('save-btn').disabled, false);

  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(savedPayloads.length, 1);
  assert.equal(savedPayloads[0].DiscordWebhookUrl, sentinel);
  assert.equal(savedPayloads[0].SenderName, 'Notifier');
  assert.equal(savedPayloads[0].AvatarUrl, 'https://example.org/icon.png');
  assert.equal(savedPayloads[0].InstanceName, 'Updated Shoko');

  // Clicking Clear marks form dirty; Discard restores clean snapshot.
  byId.get('webhook-clear-btn').click();
  assert.equal(byId.get('save-btn').disabled, false);
  assert.equal(byId.get('webhook-clear-btn').textContent, 'Undo Clear');

  byId.get('discard-btn').click();
  assert.equal(byId.get('save-btn').disabled, true);
  assert.equal(byId.get('webhook-clear-btn').textContent, 'Clear');
});

test('validation errors from PUT render in status banner without discarding edits', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const harness = createHarness({
    fetchHandler: (url, options) => {
      if (url.endsWith(`/Configuration/${configId}`) && options.method === 'PUT') {
        return jsonResponse({
          ValidationErrors: {
            DiscordWebhookUrl: ['The Discord Webhook URL must be a valid HTTPS Discord webhook endpoint.'],
          },
        });
      }
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: null,
        EnabledEvents: { ReleaseSaved: true },
      });
    },
  });

  await harness.flush();

  const { byId } = harness;
  byId.get('webhook-url').value = 'http://invalid.example/webhook';
  byId.get('webhook-url').dispatchEvent({ type: 'input' });
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  const banner = byId.get('status-banner');
  assert.equal(banner.classList.contains('hidden'), false);
  assert.equal(banner.classList.contains('theme-danger'), true);
  assert.equal(byId.get('webhook-url').value, 'http://invalid.example/webhook');
});

test('HTTP 401/403 switches to auth panel, and an embedded page scrolls inside its frame', async () => {
  const embeddedHarness = createHarness({
    embedded: true,
    fetchHandler: () => jsonResponse({}, 401),
  });
  await embeddedHarness.flush();

  assert.equal(embeddedHarness.byId.get('auth-panel').classList.contains('hidden'), false);
  assert.equal(embeddedHarness.byId.get('settings-form').classList.contains('hidden'), true);
  assert.equal(embeddedHarness.documentElement.classList.contains('metia-embedded'), true);
  // Growing the frame would leave the sticky save bar and the toasts out of view, so its height is left to Shoko.
  assert.equal(embeddedHarness.frameElement.style.height, undefined);

  const standaloneHarness = createHarness({
    embedded: false,
    sessionApiKey: '',
    fetchHandler: () => jsonResponse({}),
  });
  await standaloneHarness.flush();

  assert.equal(standaloneHarness.byId.get('auth-panel').classList.contains('hidden'), false);
  assert.equal(standaloneHarness.documentElement.classList.contains('metia-embedded'), false);
});

test('saving settings preserves existing Batching configuration in PUT payload', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const savedPayloads = [];
  const batchingConfig = {
    Enabled: true,
    WindowSeconds: 20,
    MaxWaitSeconds: 90,
    MinimumBatchSize: 3,
  };

  const harness = createHarness({
    fetchHandler: (url, options) => {
      if (url.endsWith(`/Configuration/${configId}`) && options.method === 'PUT') {
        savedPayloads.push(JSON.parse(options.body));
        return jsonResponse({});
      }
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: null,
        InstanceName: 'Initial',
        EnabledEvents: { ReleaseSaved: true },
        Batching: batchingConfig,
      });
    },
  });

  await harness.flush();

  const { byId } = harness;
  byId.get('instance-name').value = 'Updated';
  byId.get('instance-name').dispatchEvent({ type: 'input' });
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(savedPayloads.length, 1);
  assert.equal(savedPayloads[0].InstanceName, 'Updated');
  assert.deepEqual(savedPayloads[0].Batching, batchingConfig);
});

test('saving settings round-trips the ReleaseDeleted and SeriesRemoved EnabledEvents keys', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const savedPayloads = [];

  const harness = createHarness({
    fetchHandler: (url, options) => {
      if (url.endsWith(`/Configuration/${configId}`) && options.method === 'PUT') {
        savedPayloads.push(JSON.parse(options.body));
        return jsonResponse({});
      }
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: null,
        InstanceName: 'Initial',
        EnabledEvents: { ReleaseSaved: true, ReleaseDeleted: true, SeriesRemoved: true },
      });
    },
  });

  await harness.flush();

  const { byId } = harness;
  byId.get('instance-name').value = 'Updated';
  byId.get('instance-name').dispatchEvent({ type: 'input' });
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(savedPayloads.length, 1);
  assert.equal(savedPayloads[0].EnabledEvents.ReleaseDeleted, true);
  assert.equal(savedPayloads[0].EnabledEvents.SeriesRemoved, true);
  assert.equal(savedPayloads[0].EnabledEvents.ReleaseSaved, true);
});

test('batching inputs fall back to the 30 / 120 second server defaults when the config omits Batching', async () => {
  const config = defaultConfig();
  delete config.Batching;
  const harness = createAppHarness({ config });
  await harness.flush();

  assert.equal(harness.byId.get('batching-window').value, '30');
  assert.equal(harness.byId.get('batching-maxwait').value, '120');
});

// Slice 1: batching inputs load, mark dirty, and save as integers.
test('batching inputs load from config, mark the form dirty, and save as integers', async () => {
  const savedPayloads = [];
  const config = defaultConfig();
  config.Batching = { Enabled: true, WindowSeconds: 20, MaxWaitSeconds: 90, MinimumBatchSize: 3 };
  const harness = createAppHarness({
    config,
    onConfigPut: body => {
      savedPayloads.push(body);
      return jsonResponse({});
    },
  });
  await harness.flush();
  const { byId } = harness;

  assert.equal(byId.get('batching-enabled').checked, true);
  assert.equal(byId.get('batching-window').value, '20');
  assert.equal(byId.get('batching-maxwait').value, '90');
  assert.equal(byId.get('batching-minsize').value, '3');
  assert.equal(byId.get('save-btn').disabled, true);

  fireInput(byId.get('batching-window'), '30');
  assert.equal(byId.get('save-btn').disabled, false);
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), false);

  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(savedPayloads.length, 1);
  assert.deepEqual(savedPayloads[0].Batching, {
    Enabled: true,
    WindowSeconds: 30,
    MaxWaitSeconds: 90,
    MinimumBatchSize: 3,
  });
});

// Slice 2: server-side batching validation errors surface at the field.
test('server batching validation errors show beside the field and keep the edited values', async () => {
  const harness = createAppHarness({
    onConfigPut: () => jsonResponse({
      ValidationErrors: {
        'Batching.MaxWaitSeconds': ['Max Wait must be at least the Debounce Window.'],
      },
    }),
  });
  await harness.flush();
  const { byId } = harness;

  fireInput(byId.get('batching-window'), '120');
  fireInput(byId.get('batching-maxwait'), '30');
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  const maxWaitError = byId.get('batching-maxwait-error');
  assert.equal(maxWaitError.classList.contains('hidden'), false);
  assert.equal(maxWaitError.textContent, 'Max Wait must be at least the Debounce Window.');
  assert.equal(byId.get('batching-window-error').classList.contains('hidden'), true);
  assert.equal(byId.get('status-banner').classList.contains('theme-danger'), true);
  assert.equal(byId.get('batching-window').value, '120');
  assert.equal(byId.get('batching-maxwait').value, '30');
  assert.equal(byId.get('save-btn').disabled, false);
});

// Slice 3: whole-number check blocks the request client-side.
test('non-integer batching input blocks the save and shows an inline message', async () => {
  const harness = createAppHarness();
  await harness.flush();
  const { byId } = harness;

  fireInput(byId.get('batching-window'), 'abc');
  fireInput(byId.get('batching-minsize'), '');
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(byId.get('batching-window-error').textContent, 'Enter a whole number.');
  assert.equal(byId.get('batching-window-error').classList.contains('hidden'), false);
  assert.equal(byId.get('batching-minsize-error').textContent, 'Enter a whole number.');
  assert.equal(byId.get('batching-maxwait-error').classList.contains('hidden'), true);
  assert.equal(byId.get('status-banner').classList.contains('theme-danger'), true);
  assert.equal(bannerLines(byId)[0], 'Validation Failed');
  assert.equal(harness.requests.filter(request => request.options.method === 'PUT').length, 0);
});

// Slice 4: new opt-in event toggles.
test('ReleaseDeleted and SeriesRemoved toggles render with their labels, load values, and change the saved payload', async () => {
  const savedPayloads = [];
  const config = defaultConfig();
  config.EnabledEvents = { ReleaseSaved: true, ReleaseDeleted: true, SeriesRemoved: false };
  const harness = createAppHarness({
    config,
    onConfigPut: body => {
      savedPayloads.push(body);
      return jsonResponse({});
    },
  });
  await harness.flush();
  const { byId } = harness;

  const toggleTexts = key => {
    const labels = byId.get('events-list').children.flatMap(group => group.children.slice(1));
    const label = labels.find(child => child.children[1] === byId.get(`evt-${key}`));
    const [name, description] = label.children[0].children;
    return [name.textContent, description.textContent];
  };
  assert.deepEqual(toggleTexts('ReleaseDeleted'), [
    'Release Deleted',
    'Notify when a matched release is removed from a video file.',
  ]);
  assert.deepEqual(toggleTexts('SeriesRemoved'), [
    'Series Removed',
    'Notify when a series is removed from the library.',
  ]);
  assert.equal(byId.get('evt-ReleaseDeleted').checked, true);
  assert.equal(byId.get('evt-SeriesRemoved').checked, false);

  byId.get('evt-SeriesRemoved').checked = true;
  byId.get('evt-ReleaseDeleted').checked = false;
  byId.get('evt-SeriesRemoved').dispatchEvent({ type: 'change' });
  assert.equal(byId.get('save-btn').disabled, false);
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(savedPayloads[0].EnabledEvents.SeriesRemoved, true);
  assert.equal(savedPayloads[0].EnabledEvents.ReleaseDeleted, false);
});

function templatesGetRequests(harness, path = TEMPLATES_PATH) {
  return harness.requests.filter(request => request.url === path && (request.options.method || 'GET') === 'GET');
}

test('Enabled Events groups every toggle under its heading', async () => {
  const harness = createAppHarness();
  await harness.flush();
  const groups = harness.byId.get('events-list').children.map(group => {
    const [heading, ...rows] = group.children;
    assert.equal(heading.tagName, 'H3');
    assert.equal(group.getAttribute('aria-labelledby'), heading.id);
    return [heading.textContent, rows.map(row => row.children[1].dataset.eventKey)];
  });
  assert.deepEqual(groups, [
    ['Matching', ['ReleaseSaved', 'MappingFailed', 'ReleaseDeleted']],
    ['Video Files', ['VideoFileDetected', 'VideoFileHashed', 'VideoFileRelocated', 'VideoFileDeleted']],
    ['Library', ['SeriesAdded', 'SeriesRemoved']],
    ['Server', ['PluginInstalledOrUpdated', 'ServerRestartRequired']]
  ]);
});

test('server event toggles default off and save independently', async () => {
  const saved = [];
  const config = defaultConfig();
  const harness = createAppHarness({ config, onConfigPut: body => {
    saved.push(body.EnabledEvents);
    config.EnabledEvents = body.EnabledEvents;
    return jsonResponse({});
  } });
  await harness.flush();
  const byId = harness.byId;
  const packageToggle = byId.get('evt-PluginInstalledOrUpdated');
  const restartToggle = byId.get('evt-ServerRestartRequired');
  assert.equal(packageToggle.checked, false);
  assert.equal(restartToggle.checked, false);
  packageToggle.checked = true;
  packageToggle.dispatchEvent({ type: 'change' });
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();
  assert.equal(saved[0].PluginInstalledOrUpdated, true);
  assert.equal(saved[0].ServerRestartRequired, false);
  restartToggle.checked = true;
  restartToggle.dispatchEvent({ type: 'change' });
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();
  assert.equal(saved[1].PluginInstalledOrUpdated, true);
  assert.equal(saved[1].ServerRestartRequired, true);
});

test('server notification preview uses the formatted server sample', async () => {
  const harness = createAppHarness({ onTemplatesGet: () => jsonResponse({
    ...templatesResponse(),
    ServerEventPreviews: {
      PluginUpdated: {
        title: 'Plugin Updated',
        description: '**Example Plugin** has been updated.',
        color: 0x5865f2,
        fields: [{ name: 'Changelog', value: 'Notes from Shoko', inline: false }]
      }
    }
  }) });
  await harness.flush();
  const byId = harness.byId;
  byId.get('tab-templates-btn').click();
  await harness.flush();
  assert.equal(byId.get('preview-source-field').classList.contains('hidden'), false);
  byId.get('preview-source').value = 'PluginUpdated';
  byId.get('preview-source').dispatchEvent({ type: 'change' });
  assert.equal(byId.get('preview-title').textContent, 'Plugin Updated');
  assert.equal(byId.get('preview-description').children[0].tagName, 'STRONG');
  assert.equal(byId.get('preview-description').children[0].children[0], 'Example Plugin');
  assert.equal(byId.get('preview-description').children[1], ' has been updated.');
  assert.equal(byId.get('preview-fields').children[0].children[1].textContent, 'Notes from Shoko');
  assert.equal(byId.get('templates-save-btn').disabled, true);
});

async function openTemplatesTab(harness) {
  harness.byId.get('tab-templates-btn').click();
  await harness.flush();
}

// Slice 5: tab shell and lazy templates load.
test('Templates tab swaps panels and loads templates once with the apikey header', async () => {
  const harness = createAppHarness();
  await harness.flush();
  const { byId } = harness;

  assert.equal(byId.get('tab-bar').classList.contains('hidden'), false);
  assert.equal(byId.get('settings-form').classList.contains('hidden'), false);
  assert.equal(byId.get('templates-panel').classList.contains('hidden'), true);
  assert.equal(byId.get('tab-settings-btn').getAttribute('aria-selected'), 'true');
  assert.equal(templatesGetRequests(harness).length, 0);

  await openTemplatesTab(harness);

  assert.equal(byId.get('settings-form').classList.contains('hidden'), true);
  assert.equal(byId.get('templates-panel').classList.contains('hidden'), false);
  assert.equal(byId.get('tab-templates-btn').getAttribute('aria-selected'), 'true');
  assert.equal(byId.get('tab-settings-btn').getAttribute('aria-selected'), 'false');
  const gets = templatesGetRequests(harness);
  assert.equal(gets.length, 1);
  assert.equal(gets[0].options.headers.get('apikey'), 'admin-key-123');

  byId.get('tab-settings-btn').click();
  assert.equal(byId.get('settings-form').classList.contains('hidden'), false);
  assert.equal(byId.get('templates-panel').classList.contains('hidden'), true);
  await openTemplatesTab(harness);
  assert.equal(templatesGetRequests(harness).length, 1);
});

test('Templates tab requests honour the reverse-proxy subpath', async () => {
  const harness = createAppHarness({ pathname: '/shoko/api/v3/Plugin/Metia/Settings' });
  await harness.flush();
  await openTemplatesTab(harness);

  assert.equal(templatesGetRequests(harness, '/shoko/api/v3/Plugin/Metia/Templates').length, 1);
});

async function createLoadedTemplatesHarness(options = {}) {
  const harness = createAppHarness(options);
  await harness.flush();
  await openTemplatesTab(harness);
  return harness;
}

function selectCard(harness, cardKey) {
  harness.byId.get('template-card-select').value = cardKey;
  harness.byId.get('template-card-select').dispatchEvent({ type: 'change' });
}

// Slice 6: card selector drives the editor inputs and the preview.
test('card selector shows each card in the editor and previews its title from that card sample tokens', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  assert.equal(byId.get('template-card-select').value, 'EpisodeMatched');
  assert.deepEqual(
    byId.get('template-card-select').children.map((option) => option.textContent),
    ['Episode Matched', 'Episodes Batched', 'Manual Interaction Needed', 'Movie Matched', 'Series Added'],
  );
  assert.equal(byId.get('template-title').value, '{embed.title}');
  assert.equal(byId.get('preview-title').textContent, "Frieren: Beyond Journey's End (2023)");

  const expectedByCard = {
    EpisodeMatched: ['{embed.title}', "Frieren: Beyond Journey's End (2023)"],
    MovieMatched: ['{embed.title}', 'Suzume (2022)'],
    EpisodesBatched: ['{batch.title}', "Frieren: Beyond Journey's End"],
    SeriesAdded: ['Added: {series.title}', 'Added: Frieren'],
    ManualInteractionNeeded: ['{embed.title}', 'Frieren - 01.mkv'],
  };
  for (const cardKey of CARD_KEYS) {
    selectCard(harness, cardKey);
    assert.deepEqual(
      [byId.get('template-title').value, byId.get('preview-title').textContent],
      expectedByCard[cardKey],
      cardKey,
    );
  }

  selectCard(harness, 'ManualInteractionNeeded');
  assert.equal(byId.get('template-description').value, '{embed.status}');
  assert.equal(byId.get('template-color-text').value, '#E67E22');
  assert.equal(byId.get('template-color-picker').value, '#e67e22');
  assert.equal(byId.get('template-show-poster').checked, false);
  assert.equal(byId.get('template-show-backdrop').checked, false);
  assert.equal(byId.get('template-field-count').textContent, '7 / 25');
});

const previewBorderColour = byId => byId.get('preview-embed').style.borderLeftColor;

test('colour picker and hex text stay in sync, drive the preview border, and mark templates dirty', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;
  assert.equal(previewBorderColour(byId), '#57f287');
  assert.equal(byId.get('templates-save-btn').disabled, true);

  fireInput(byId.get('template-color-picker'), '#3498db');
  assert.equal(byId.get('template-color-text').value, '#3498DB');
  assert.equal(previewBorderColour(byId), '#3498db');
  assert.equal(byId.get('templates-save-btn').disabled, false);
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), false);

  fireInput(byId.get('template-color-text'), '#abc');
  assert.equal(byId.get('template-color-picker').value, '#aabbcc');
  assert.equal(previewBorderColour(byId), '#aabbcc');

  fireInput(byId.get('template-color-text'), 'banana');
  assert.equal(previewBorderColour(byId), 'var(--dc-embed-bar)');
  assert.equal(byId.get('template-color-picker').value, '#aabbcc');

  fireInput(byId.get('template-color-text'), '0x57F287');
  assert.equal(byId.get('template-color-picker').value, '#57f287');
});

const fieldNames = (byId, count) =>
  Array.from({ length: count }, (_, index) => byId.get(`template-field-${index}-name`).value);

// Slice 7: ordered field editing.
test('fields can be added, edited, reordered and removed, and the saved body keeps that order', async () => {
  const savedBodies = [];
  const harness = await createLoadedTemplatesHarness({
    onTemplatesPut: body => {
      savedBodies.push(body);
      return jsonResponse({ Templates: body });
    },
  });
  const { byId } = harness;

  assert.equal(byId.get('template-field-count').textContent, '11 / 25');
  assert.equal(byId.get('template-field-0-name').value, 'Overview');
  assert.equal(byId.get('template-field-0-value').value, '{episode.overview}');
  assert.equal(byId.get('template-field-0-inline').checked, false);
  assert.equal(byId.get('template-field-1-inline').checked, true);
  assert.equal(byId.get('template-field-0-up').disabled, true);
  assert.equal(byId.get('template-field-0-down').disabled, false);
  assert.equal(byId.get('template-field-10-down').disabled, true);
  assert.equal(byId.get('template-field-0-up').getAttribute('aria-label'), 'Move field 1 up');

  byId.get('template-add-field-btn').click();
  assert.equal(byId.get('template-field-count').textContent, '12 / 25');
  assert.equal(byId.get('template-field-11-name').value, '');
  assert.equal(byId.get('template-field-11-inline').checked, true);
  assert.equal(byId.get('template-field-11-name').focused, true);

  fireInput(byId.get('template-field-11-name'), 'Extra');
  fireInput(byId.get('template-field-11-value'), '{series.title}');

  byId.get('template-field-11-up').click();
  assert.deepEqual(fieldNames(byId, 12).slice(9), ['Links', 'Extra', 'Release']);

  byId.get('template-field-0-down').click();
  assert.deepEqual(fieldNames(byId, 12).slice(0, 3), ['Rating', 'Overview', 'Genres']);

  byId.get('template-field-0-remove').click();
  assert.equal(byId.get('template-field-count').textContent, '11 / 25');
  assert.deepEqual(fieldNames(byId, 11), [
    'Overview', 'Genres', 'Quality', 'Codecs', 'Group', 'Size', 'Languages', 'Subtitles', 'Links', 'Extra', 'Release',
  ]);

  byId.get('templates-save-btn').click();
  await harness.flush();

  assert.equal(savedBodies.length, 1);
  assert.deepEqual(
    savedBodies[0].EpisodeMatched.Fields.map(field => field.Name),
    ['Overview', 'Genres', 'Quality', 'Codecs', 'Group', 'Size', 'Languages', 'Subtitles', 'Links', 'Extra', 'Release'],
  );
  assert.deepEqual(savedBodies[0].EpisodeMatched.Fields[9], { Name: 'Extra', Value: '{series.title}', Inline: true });
});

test('Add Field is disabled once a card reaches 25 fields', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  for (let added = 0; added < 14; added += 1) {
    assert.equal(byId.get('template-add-field-btn').disabled, false);
    byId.get('template-add-field-btn').click();
  }

  assert.equal(byId.get('template-field-count').textContent, '25 / 25');
  assert.equal(byId.get('template-add-field-btn').disabled, true);

  byId.get('template-field-24-remove').click();
  assert.equal(byId.get('template-add-field-btn').disabled, false);
});

test('typing in a field input does not rebuild the field rows', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;
  const nameInput = byId.get('template-field-2-name');

  fireInput(nameInput, 'Genre list');

  assert.equal(byId.get('template-field-2-name'), nameInput);
  assert.equal(byId.get('templates-save-btn').disabled, false);
});

// Slice 8: Visual <-> Raw JSON.
test('Raw JSON shows the active card, applies valid edits to the visual editor, and blocks invalid JSON', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;
  selectCard(harness, 'SeriesAdded');

  byId.get('template-mode-raw-btn').click();
  assert.equal(byId.get('template-visual-editor').classList.contains('hidden'), true);
  assert.equal(byId.get('template-raw-editor').classList.contains('hidden'), false);
  assert.equal(byId.get('template-mode-raw-btn').getAttribute('aria-pressed'), 'true');
  assert.equal(byId.get('template-mode-visual-btn').getAttribute('aria-pressed'), 'false');
  const shownJson = JSON.parse(byId.get('template-raw-json').value);
  assert.equal(shownJson.Title, 'Added: {series.title}');
  assert.equal(shownJson.Fields.length, 5);
  assert.equal(byId.get('template-raw-json').value.includes('\n  "Title"'), true);

  // A valid edit flows into the draft, the preview and (after switching back) the visual inputs.
  shownJson.Title = 'Raw: {series.title}';
  shownJson.Color = 3447003;
  fireInput(byId.get('template-raw-json'), JSON.stringify(shownJson, null, 2));
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), true);
  assert.equal(byId.get('preview-title').textContent, 'Raw: Frieren');
  assert.equal(byId.get('templates-save-btn').disabled, false);
  byId.get('template-mode-visual-btn').click();
  assert.equal(byId.get('template-visual-editor').classList.contains('hidden'), false);
  assert.equal(byId.get('template-title').value, 'Raw: {series.title}');
  assert.equal(byId.get('template-color-text').value, '#3498DB');

  // Invalid JSON surfaces the parse error, keeps the last good draft, and disables saving and leaving.
  byId.get('template-mode-raw-btn').click();
  fireInput(byId.get('template-raw-json'), '{ "Title": ');
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), false);
  assert.notEqual(byId.get('template-raw-error').textContent, '');
  assert.equal(byId.get('templates-save-btn').disabled, true);
  assert.equal(byId.get('preview-title').textContent, 'Raw: Frieren');

  byId.get('template-mode-visual-btn').click();
  assert.equal(byId.get('template-raw-editor').classList.contains('hidden'), false);
  assert.equal(bannerLines(byId).includes('Fix the JSON error before leaving Raw JSON mode.'), true);
  assert.equal(byId.get('status-banner').classList.contains('theme-warning'), true);

  selectCard(harness, 'MovieMatched');
  assert.equal(byId.get('template-card-select').value, 'SeriesAdded');

  // Shape errors from normalisation are reported the same way, and fixing the JSON re-enables everything.
  fireInput(byId.get('template-raw-json'), '{ "Title": 5 }');
  assert.equal(byId.get('template-raw-error').textContent, 'Title must be a string or null.');
  fireInput(byId.get('template-raw-json'), '{ "Title": "Fixed", "Fields": [] }');
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), true);
  assert.equal(byId.get('templates-save-btn').disabled, false);

  // Switching card while in raw mode (no error) refreshes the textarea.
  selectCard(harness, 'MovieMatched');
  assert.equal(JSON.parse(byId.get('template-raw-json').value).Title, '{embed.title}');
});

// Slice 9: token reference chips.
test('token chips are grouped and insert at the caret of the last focused input', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  const groupTitles = byId.get('token-groups').children.map(group => group.children[0].textContent);
  assert.deepEqual(groupTitles, ['Embed', 'Series', 'Episode & TMDB', 'Batch', 'Media', 'Release & File', 'Links & Errors']);
  assert.equal(byId.get('token-chip-series.title').textContent, '{series.title}');
  assert.equal(byId.get('token-chip-embed.url').textContent, '{embed.url}');

  const title = byId.get('template-title');
  fireInput(title, 'New: ');
  title.focus();
  title.selectionStart = 5;
  title.selectionEnd = 5;
  byId.get('token-chip-series.title').click();

  assert.equal(title.value, 'New: {series.title}');
  assert.equal(title.selectionStart, 19);
  assert.equal(title.selectionEnd, 19);
  assert.equal(title.focused, true);
  assert.equal(byId.get('preview-title').textContent, 'New: Frieren');
  assert.equal(byId.get('templates-save-btn').disabled, false);

  // A non-empty selection is replaced.
  title.selectionStart = 0;
  title.selectionEnd = 4;
  byId.get('token-chip-series.rating').click();
  assert.equal(title.value, '{series.rating} {series.title}');

  // Field inputs are tracked too.
  const fieldValue = byId.get('template-field-1-value');
  fieldValue.focus();
  fieldValue.selectionStart = 0;
  fieldValue.selectionEnd = fieldValue.value.length;
  byId.get('token-chip-series.title').click();
  assert.equal(byId.get('template-field-1-value').value, '{series.title}');
  assert.equal(title.value, '{series.rating} {series.title}');
});

const CLIPBOARD_FAILURE_MESSAGE = "Couldn't copy the token to the clipboard. Click a template field first, then choose a token.";

test('token chips copy to the clipboard when no input has been focused', async () => {
  const copied = [];
  const harness = await createLoadedTemplatesHarness({
    navigator: { clipboard: { writeText: async text => { copied.push(text); } } },
  });
  const { byId } = harness;

  byId.get('token-chip-media.quality').click();
  await harness.flush();

  assert.deepEqual(copied, ['{media.quality}']);
  assert.equal(byId.get('token-chip-media.quality').textContent, 'Copied!');
  assert.equal(harness.timers.length, 1);
  assert.equal(harness.timers[0].delayMs, 1200);

  harness.timers[0].callback();
  assert.equal(byId.get('token-chip-media.quality').textContent, '{media.quality}');
});

test('token chips explain what to do when the clipboard is unavailable', async () => {
  const harness = await createLoadedTemplatesHarness({ navigator: {} });
  const { byId } = harness;

  byId.get('token-chip-media.quality').click();
  await harness.flush();

  assert.deepEqual(bannerLines(byId), [CLIPBOARD_FAILURE_MESSAGE]);
  assert.equal(byId.get('status-banner').classList.contains('theme-warning'), true);
  assert.equal(byId.get('token-chip-media.quality').textContent, '{media.quality}');
});

test('token chips report a rejected clipboard write instead of failing silently', async () => {
  const harness = await createLoadedTemplatesHarness({
    navigator: { clipboard: { writeText: async () => { throw new Error('denied'); } } },
  });
  const { byId } = harness;

  byId.get('token-chip-media.quality').click();
  await harness.flush();

  assert.deepEqual(bannerLines(byId), [CLIPBOARD_FAILURE_MESSAGE]);
});

const previewFieldTexts = byId =>
  byId.get('preview-fields').children.map(field => [field.children[0].textContent, field.children[1].textContent]);

// Slice 10: preview fidelity and safety.
test('preview omits fields whose tokens are all empty, keeps static fields, and shows Discord layout details', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  byId.get('template-add-field-btn').click();
  fireInput(byId.get('template-field-11-name'), 'HDR');
  fireInput(byId.get('template-field-11-value'), '{media.hdr}');
  byId.get('template-add-field-btn').click();
  fireInput(byId.get('template-field-12-name'), 'Static');
  fireInput(byId.get('template-field-12-value'), 'always shown');
  byId.get('template-add-field-btn').click();
  fireInput(byId.get('template-field-13-name'), 'Mixed');
  fireInput(byId.get('template-field-13-value'), '{media.hdr}{media.quality}');
  byId.get('template-add-field-btn').click();
  fireInput(byId.get('template-field-14-name'), '{media.hdr}');
  fireInput(byId.get('template-field-14-value'), 'name token is empty');
  byId.get('template-add-field-btn').click();
  fireInput(byId.get('template-field-15-name'), 'Blank value');
  fireInput(byId.get('template-field-15-value'), '   ');

  const rendered = previewFieldTexts(byId);
  assert.deepEqual(rendered.slice(0, 3), [
    ['Overview', 'Frieren recalls the hero party.'],
    ['Rating', '9.3'],
    ['Genres', 'Adventure, Drama, Fantasy'],
  ]);
  assert.deepEqual(rendered.slice(11), [
    ['Static', 'always shown'],
    ['Mixed', 'BluRay-1080p'],
  ]);
  assert.equal(rendered.length, 13);

  const overview = byId.get('preview-fields').children[0];
  const rating = byId.get('preview-fields').children[1];
  assert.equal(overview.classList.contains('inline'), false);
  assert.equal(rating.classList.contains('inline'), true);

  assert.equal(byId.get('preview-author').textContent, 'Home Shoko');
  assert.equal(byId.get('preview-description').textContent, 'Episode Matched');
  assert.equal(byId.get('preview-footer').textContent, 'Metia');
  assert.equal(byId.get('preview-poster').textContent, 'Poster');
  assert.equal(byId.get('preview-backdrop').textContent, 'Backdrop');

  byId.get('template-show-poster').checked = false;
  byId.get('template-show-poster').dispatchEvent({ type: 'change' });
  byId.get('template-show-backdrop').checked = false;
  byId.get('template-show-backdrop').dispatchEvent({ type: 'change' });
  assert.equal(byId.get('preview-poster'), undefined);
  assert.equal(byId.get('preview-backdrop'), undefined);
});

test('the Manual Interaction Needed card locks the artwork toggles, shows a note, and draws no art placeholders', async () => {
  const response = templatesResponse();
  response.Templates.ManualInteractionNeeded.ShowPoster = true;
  response.Templates.ManualInteractionNeeded.ShowBackdrop = true;
  const harness = await createLoadedTemplatesHarness({
    onTemplatesGet: () => jsonResponse(response),
    onTemplatesPut: body => jsonResponse({ Templates: body }),
  });
  const { byId } = harness;
  const artworkLocked = () => [byId.get('template-show-poster').disabled, byId.get('template-show-backdrop').disabled];

  assert.deepEqual(artworkLocked(), [false, false]);
  assert.equal(byId.get('template-artwork-note').classList.contains('hidden'), true);

  selectCard(harness, 'ManualInteractionNeeded');
  assert.deepEqual(artworkLocked(), [true, true]);
  assert.equal(byId.get('template-artwork-note').classList.contains('hidden'), false);
  assert.equal(byId.get('preview-poster'), undefined);
  assert.equal(byId.get('preview-backdrop'), undefined);
  assert.equal(byId.get('preview-embed').classList.contains('has-poster'), false);

  // The draft flags are left alone, so the saved template is not rewritten.
  assert.equal(byId.get('template-show-poster').checked, true);

  // A request finishing runs setBusy(false), which must not re-enable the locked toggles.
  fireInput(byId.get('template-title'), 'Edited');
  byId.get('templates-save-btn').click();
  await harness.flush();
  assert.deepEqual(artworkLocked(), [true, true]);

  selectCard(harness, 'EpisodeMatched');
  assert.deepEqual(artworkLocked(), [false, false]);
  assert.equal(byId.get('template-artwork-note').classList.contains('hidden'), true);
  assert.equal(byId.get('preview-poster').textContent, 'Poster');
  assert.equal(byId.get('preview-backdrop').textContent, 'Backdrop');
});

test('preview author follows the Instance Name input and defaults to Metia', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  fireInput(byId.get('instance-name'), '  Basement NAS ');
  assert.equal(byId.get('preview-author').textContent, 'Basement NAS');

  fireInput(byId.get('instance-name'), '   ');
  assert.equal(byId.get('preview-author').textContent, 'Metia');
});

test('preview shows the webhook sender like Discord: configured name and avatar, else Metia and the Shoko logo', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;
  const avatar = () => byId.get('embed-preview').children[0].children[0];
  const header = () => byId.get('embed-preview').children[0].children[1].children[0];

  assert.equal(byId.get('preview-username').textContent, 'Metia');
  assert.equal(header().children[1].textContent, 'APP');
  assert.match(header().children[2].textContent, /^Today at /);
  assert.match(avatar().src, /^https:\/\/wsrv\.nl\//);

  fireInput(byId.get('sender-name'), '  Shoko Metia ');
  fireInput(byId.get('avatar-url'), 'https://example.com/me.png');
  assert.equal(byId.get('preview-username').textContent, 'Shoko Metia');
  assert.equal(avatar().src, 'https://example.com/me.png');

  // Only an https URL is ever loaded; anything else falls back to the default, as the server refuses it.
  fireInput(byId.get('avatar-url'), 'javascript:alert(1)');
  assert.match(avatar().src, /^https:\/\/wsrv\.nl\//);
});

test('preview renders Discord markdown in field values as links and formatting, never as markup', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  byId.get('template-add-field-btn').click();
  fireInput(byId.get('template-field-11-name'), 'Links');
  fireInput(byId.get('template-field-11-value'), '[AniDB](https://anidb.net/anime/1) / **bold** [bad](javascript:alert(1)) <b>x</b>');

  const fields = byId.get('preview-fields').children;
  const value = fields[fields.length - 1].children[1];
  const [link, separator, bold, rest] = value.children;
  assert.equal(link.tagName, 'A');
  assert.equal(link.textContent, 'AniDB');
  assert.equal(link.getAttribute('href'), 'https://anidb.net/anime/1');
  assert.equal(link.getAttribute('rel'), 'noopener noreferrer');
  assert.equal(separator, ' / ');
  assert.equal(bold.tagName, 'STRONG');
  assert.equal(bold.children[0], 'bold');
  assert.equal(rest, ' [bad](javascript:alert(1)) <b>x</b>');
  assert.equal(value.children.length, 4);
});

/** A Shoko page whose computed theme values can change, plus a MutationObserver the test can trigger. */
function createThemedParent(initialValues) {
  let values = { ...initialValues };
  const observers = [];
  const listeners = [];
  const themeLink = { addEventListener: (type, fn) => listeners.push(fn) };
  const body = { className: 'theme-custom theme-shoko-gray' };
  const parentWindow = {
    document: {
      body,
      styleSheets: [],
      baseURI: 'http://shoko.test/webui/',
      querySelector: () => body,
      getElementById: id => (id === 'theme-css' ? themeLink : null),
    },
    getComputedStyle: () => ({ getPropertyValue: name => values[name] ?? '' }),
  };
  class FakeMutationObserver {
    constructor(callback) {
      this.callback = callback;
      this.targets = [];
      observers.push(this);
    }

    observe(target, options) {
      this.targets.push({ target, options });
    }
  }
  return {
    parentWindow,
    MutationObserver: FakeMutationObserver,
    observers,
    switchTheme(next) {
      values = { ...next };
      observers.forEach(observer => observer.callback([]));
    },
    loadThemeStylesheet(next) {
      values = { ...next };
      listeners.forEach(fn => fn());
    },
  };
}

test('embedded page copies the Shoko theme: colours, button and border variables, colour scheme and font', () => {
  const themed = createThemedParent({
    '--panel-background': '#f4f1ea',
    '--button-primary-hover': '#64b3ff',
    '--button-secondary-border': '#c9c2b4',
    'color-scheme': 'light',
    'font-family': 'Sora, ui-sans-serif, system-ui',
  });
  const harness = createHarness({ parentWindow: themed.parentWindow, MutationObserver: themed.MutationObserver });
  const root = harness.documentElement.style;

  assert.equal(root.getPropertyValue('--panel-background'), '#f4f1ea');
  assert.equal(root.getPropertyValue('--button-primary-hover'), '#64b3ff');
  assert.equal(root.getPropertyValue('--button-secondary-border'), '#c9c2b4');
  assert.equal(root.getPropertyValue('color-scheme'), 'light');
  assert.equal(root.getPropertyValue('font-family'), 'Sora, ui-sans-serif, system-ui');
  assert.equal(harness.documentElement.classList.contains('metia-embedded'), true);
  // The theme the parent leaves out falls back to the built-in default rather than staying unset to an old value.
  assert.equal(root.properties.has('--panel-text'), false);
});

test('embedded page follows a theme change in Shoko without reloading', () => {
  const themed = createThemedParent({ '--panel-background': '#2c333e', '--panel-text': '#cfd8e3', 'color-scheme': 'dark' });
  const harness = createHarness({ parentWindow: themed.parentWindow, MutationObserver: themed.MutationObserver });
  const root = harness.documentElement.style;

  const watched = themed.observers.flatMap(observer => observer.targets.map(entry => entry.options.attributeFilter[0]));
  assert.deepEqual(watched, ['class', 'href']);

  themed.switchTheme({ '--panel-background': '#f4f1ea', 'color-scheme': 'light' });
  assert.equal(root.getPropertyValue('--panel-background'), '#f4f1ea');
  assert.equal(root.getPropertyValue('color-scheme'), 'light');
  assert.equal(root.properties.has('--panel-text'), false);

  themed.loadThemeStylesheet({ '--panel-background': '#101418', 'color-scheme': 'dark' });
  assert.equal(root.getPropertyValue('--panel-background'), '#101418');
  assert.equal(root.getPropertyValue('color-scheme'), 'dark');
});

test('the Raw JSON label names the card being edited', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  byId.get('template-mode-raw-btn').click();
  assert.equal(byId.get('template-raw-label').textContent, 'Episode Matched JSON');

  selectCard(harness, 'ManualInteractionNeeded');
  assert.equal(byId.get('template-raw-label').textContent, 'Manual Interaction Needed JSON');
});

test('preview renders a fenced code block as one block without its backticks', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  byId.get('template-add-field-btn').click();
  fireInput(byId.get('template-field-11-name'), 'Release');
  fireInput(byId.get('template-field-11-value'), '```\n[Group] Show - 07.mkv\n```');

  const fields = byId.get('preview-fields').children;
  const [block] = fields[fields.length - 1].children[1].children;
  assert.equal(block.tagName, 'PRE');
  assert.equal(block.children[0].textContent, '[Group] Show - 07.mkv');
});

test('field row buttons are icon-only with accessible names', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  const remove = byId.get('template-field-0-remove');
  assert.equal(remove.textContent, '');
  assert.equal(remove.dataset.icon, 'remove');
  assert.equal(remove.title, 'Remove');
  assert.equal(remove.getAttribute('aria-label'), 'Remove field 1');
});

test('preview drops empty descriptions and truncates over-long titles like the server', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  fireInput(byId.get('template-description'), '{media.hdr}');
  assert.equal(byId.get('preview-description'), undefined);

  fireInput(byId.get('template-title'), 'x'.repeat(300));
  const title = byId.get('preview-title').textContent;
  assert.equal(title.length, 256);
  assert.equal(title.endsWith('xxx...'), true);
});

test('preview title links only for an http(s) embed.url sample token', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  const episodeTitle = byId.get('preview-title');
  assert.equal(episodeTitle.tagName, 'A');
  assert.equal(episodeTitle.getAttribute('href'), 'https://shoko.example.com/webui/collection/series/42');
  assert.equal(episodeTitle.getAttribute('target'), '_blank');
  assert.equal(episodeTitle.getAttribute('rel'), 'noopener noreferrer');

  selectCard(harness, 'MovieMatched');
  assert.equal(byId.get('preview-title').tagName, 'DIV');
  assert.equal(byId.get('preview-title').getAttribute('href'), null);

  const unsafe = templatesResponse();
  unsafe.SampleTokens.EpisodeMatched['embed.url'] = 'javascript:alert(1)';
  const unsafeHarness = await createLoadedTemplatesHarness({ onTemplatesGet: () => jsonResponse(unsafe) });
  assert.equal(unsafeHarness.byId.get('preview-title').tagName, 'DIV');
  assert.equal(unsafeHarness.byId.get('preview-title').getAttribute('href'), null);
});

test('preview renders markup typed into the template as literal text', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;
  const attack = '<img src=x onerror=alert(1)>';

  fireInput(byId.get('template-title'), attack);
  fireInput(byId.get('template-description'), attack);
  fireInput(byId.get('template-field-0-name'), attack);
  fireInput(byId.get('template-field-0-value'), `${attack} {series.title}`);

  assert.equal(byId.get('preview-title').textContent, attack);
  assert.equal(byId.get('preview-title').children.length, 0);
  assert.equal(byId.get('preview-description').textContent, attack);
  assert.equal(byId.get('preview-description').children.length, 0);
  assert.deepEqual(previewFieldTexts(byId)[0], [attack, `${attack} Frieren`]);
  assert.equal(byId.get('preview-fields').children[0].children[0].children.length, 0);
});

test('settings.html script never uses HTML-string DOM APIs', () => {
  const source = extractScriptSource(settingsHtml);
  assert.doesNotMatch(source, /innerHTML|outerHTML|insertAdjacentHTML/);
});

// Slice 11: saving templates.
test('Save Templates PUTs the full five-card set, clears dirty state, and confirms', async () => {
  const savedRequests = [];
  const harness = await createLoadedTemplatesHarness({
    onTemplatesPut: body => {
      savedRequests.push(body);
      return jsonResponse({ Templates: body });
    },
  });
  const { byId } = harness;

  fireInput(byId.get('template-title'), 'Matched: {series.title}');
  assert.equal(byId.get('templates-save-btn').disabled, false);
  assert.equal(byId.get('templates-discard-btn').disabled, false);
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), false);

  byId.get('templates-save-btn').click();
  await harness.flush();

  const putRequest = harness.requests.find(request => request.options.method === 'PUT');
  assert.equal(putRequest.url, TEMPLATES_PATH);
  assert.equal(putRequest.options.headers.get('apikey'), 'admin-key-123');
  assert.equal(putRequest.options.headers.get('Content-Type'), 'application/json');
  assert.deepEqual(Object.keys(savedRequests[0]), CARD_KEYS);
  assert.equal(savedRequests[0].EpisodeMatched.Title, 'Matched: {series.title}');
  assert.equal(savedRequests[0].SeriesAdded.Title, 'Added: {series.title}');
  assert.equal(savedRequests[0].ManualInteractionNeeded.Color, '#E67E22');
  assert.equal(savedRequests[0].MovieMatched.Fields.length, 11);

  assert.deepEqual(bannerLines(byId), ['Templates saved.']);
  assert.equal(byId.get('status-banner').classList.contains('theme-important'), true);
  assert.equal(byId.get('templates-save-btn').disabled, true);
  assert.equal(byId.get('templates-discard-btn').disabled, true);
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), true);
  assert.equal(byId.get('template-title').value, 'Matched: {series.title}');
});

test('a 400 from Save Templates lists the server errors and keeps the draft', async () => {
  const harness = await createLoadedTemplatesHarness({
    onTemplatesPut: () => jsonResponse(
      { Errors: { 'EpisodeMatched.Fields[2].Name': ['Field name must not be empty.'], Body: ['Check the template set.'] } },
      400,
    ),
  });
  const { byId } = harness;

  fireInput(byId.get('template-title'), 'Edited');
  byId.get('templates-save-btn').click();
  await harness.flush();

  assert.equal(byId.get('status-banner').classList.contains('theme-danger'), true);
  assert.deepEqual(bannerLines(byId), [
    'Error',
    'EpisodeMatched.Fields[2].Name: Field name must not be empty.',
    'Body: Check the template set.',
  ]);
  assert.equal(byId.get('template-title').value, 'Edited');
  assert.equal(byId.get('templates-save-btn').disabled, false);
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), false);
});

test('a 413 from Save Templates shows the size error in the banner', async () => {
  const harness = await createLoadedTemplatesHarness({
    onTemplatesPut: () => jsonResponse({ Errors: { Body: ['Request body must not exceed 65536 bytes.'] } }, 413),
  });
  const { byId } = harness;

  fireInput(byId.get('template-title'), 'Edited');
  byId.get('templates-save-btn').click();
  await harness.flush();

  assert.deepEqual(bannerLines(byId), ['Error', 'Body: Request body must not exceed 65536 bytes.']);
});

// Slice 12: discarding and cross-tab drafts.
test('Discard Changes restores the saved card in visual and raw mode and clears dirty state', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  fireInput(byId.get('template-title'), 'Edited title');
  byId.get('template-add-field-btn').click();
  byId.get('template-show-poster').checked = false;
  byId.get('template-show-poster').dispatchEvent({ type: 'change' });

  // Drafts and dirty state survive a trip to the Settings tab without another request.
  byId.get('tab-settings-btn').click();
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), false);
  await openTemplatesTab(harness);
  assert.equal(byId.get('template-title').value, 'Edited title');
  assert.equal(templatesGetRequests(harness).length, 1);

  byId.get('templates-discard-btn').click();
  assert.equal(byId.get('template-title').value, '{embed.title}');
  assert.equal(byId.get('template-field-count').textContent, '11 / 25');
  assert.equal(byId.get('template-show-poster').checked, true);
  assert.equal(byId.get('preview-title').textContent, "Frieren: Beyond Journey's End (2023)");
  assert.equal(byId.get('templates-save-btn').disabled, true);
  assert.equal(byId.get('templates-discard-btn').disabled, true);
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), true);

  byId.get('template-mode-raw-btn').click();
  fireInput(byId.get('template-raw-json'), '{ broken');
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), false);
  byId.get('templates-discard-btn').click();
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), true);
  assert.equal(JSON.parse(byId.get('template-raw-json').value).Title, '{embed.title}');
  assert.equal(byId.get('templates-save-btn').disabled, true);
});

test('settings and templates dirty states both feed the header badge independently', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  fireInput(byId.get('template-title'), 'Edited');
  fireInput(byId.get('instance-name'), 'Renamed');
  byId.get('templates-discard-btn').click();
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), false);
  assert.equal(byId.get('save-btn').disabled, false);

  byId.get('discard-btn').click();
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), true);
});

test('template controls and tabs are disabled during a request and restored afterwards', async () => {
  let releaseSave;
  const saveGate = new Promise(resolve => { releaseSave = resolve; });
  const harness = await createLoadedTemplatesHarness({
    onTemplatesPut: async body => {
      await saveGate;
      return jsonResponse({ Templates: body });
    },
  });
  const { byId } = harness;

  fireInput(byId.get('template-title'), 'Edited');
  byId.get('templates-save-btn').click();
  await harness.flush();

  for (const id of ['template-title', 'template-card-select', 'template-add-field-btn', 'template-field-1-up',
    'template-mode-raw-btn', 'token-chip-series.title', 'tab-settings-btn', 'tab-templates-btn', 'templates-save-btn']) {
    assert.equal(byId.get(id).disabled, true, id);
  }

  releaseSave();
  await harness.flush();

  for (const id of ['template-title', 'template-card-select', 'template-add-field-btn', 'template-field-1-up',
    'template-field-0-down', 'template-mode-raw-btn', 'token-chip-series.title', 'tab-settings-btn', 'tab-templates-btn']) {
    assert.equal(byId.get(id).disabled, false, id);
  }
  assert.equal(byId.get('template-field-0-up').disabled, true);
  assert.equal(byId.get('template-field-10-down').disabled, true);
  assert.equal(byId.get('templates-save-btn').disabled, true);
});

// Slice 13: reset to defaults.
test('Reset Templates asks for confirmation, performs the action, then reloads the editor and preview', async () => {
  let templatesGetCount = 0;
  const harness = await createLoadedTemplatesHarness({
    onTemplatesGet: () => {
      templatesGetCount += 1;
      const response = templatesResponse();
      if (templatesGetCount > 1) response.Templates.SeriesAdded.Title = response.Defaults.SeriesAdded.Title;
      return jsonResponse(response);
    },
  });
  const { byId } = harness;

  selectCard(harness, 'SeriesAdded');
  assert.equal(byId.get('template-title').value, 'Added: {series.title}');
  fireInput(byId.get('template-description'), 'unsaved edit');

  assert.equal(byId.get('reset-confirm-box').classList.contains('hidden'), true);
  byId.get('reset-templates-btn').click();
  assert.equal(byId.get('reset-confirm-box').classList.contains('hidden'), false);

  byId.get('reset-cancel-btn').click();
  assert.equal(byId.get('reset-confirm-box').classList.contains('hidden'), true);
  assert.equal(harness.requests.some(request => request.url.includes('PerformAction')), false);

  byId.get('reset-templates-btn').click();
  byId.get('reset-confirm-btn').click();
  await harness.flush();

  const actionIndex = harness.requests.findIndex(request => request.url.includes('PerformAction'));
  assert.notEqual(actionIndex, -1);
  const action = harness.requests[actionIndex];
  assert.equal(action.url, `/api/v3/Configuration/${CONFIG_ID}/PerformAction?actionName=ResetTemplates`);
  assert.equal(action.options.method, 'POST');
  assert.equal(templatesGetRequests(harness).length, 2);
  assert.equal(harness.requests.indexOf(templatesGetRequests(harness)[1]) > actionIndex, true);

  assert.equal(byId.get('reset-confirm-box').classList.contains('hidden'), true);
  assert.equal(byId.get('template-card-select').value, 'SeriesAdded');
  assert.equal(byId.get('template-title').value, '{embed.title}');
  assert.equal(byId.get('template-description').value, '{embed.status}');
  assert.equal(byId.get('preview-title').textContent, 'Frieren (2023)');
  assert.equal(byId.get('templates-save-btn').disabled, true);
  assert.equal(byId.get('dirty-badge').classList.contains('hidden'), true);
  assert.deepEqual(bannerLines(byId), ['Notification templates reset to defaults.']);
});

test('a failed reset action does not reload or discard the templates draft', async () => {
  const harness = await createLoadedTemplatesHarness({
    onPerformAction: () => jsonResponse({ Message: 'Reset failed.' }, 500),
  });
  const { byId } = harness;

  fireInput(byId.get('template-title'), 'Keep me');
  byId.get('reset-templates-btn').click();
  byId.get('reset-confirm-btn').click();
  await harness.flush();

  assert.equal(templatesGetRequests(harness).length, 1);
  assert.equal(byId.get('template-title').value, 'Keep me');
  assert.equal(byId.get('status-banner').classList.contains('theme-danger'), true);
});

test('a reset reported as a Danger message with HTTP 200 does not reload or discard the templates draft', async () => {
  const harness = await createLoadedTemplatesHarness({
    onPerformAction: () => jsonResponse({
      Messages: [{ Theme: 'Danger', Message: 'Failed to reset notification templates. Check the Shoko Server log.' }],
    }),
  });
  const { byId } = harness;

  fireInput(byId.get('template-title'), 'Keep me');
  byId.get('reset-templates-btn').click();
  byId.get('reset-confirm-btn').click();
  await harness.flush();

  assert.equal(templatesGetRequests(harness).length, 1);
  assert.equal(byId.get('template-title').value, 'Keep me');
  assert.equal(byId.get('templates-save-btn').disabled, false);
  assert.equal(byId.get('status-banner').classList.contains('theme-danger'), true);
  assert.deepEqual(bannerLines(byId), ['Failed to reset notification templates. Check the Shoko Server log.']);
});

// Slice 14: authorisation failures on the Templates endpoint.
for (const [status, expectedTitle] of [[401, 'API Key Required'], [403, 'Access Denied']]) {
  test(`a ${status} from the Templates endpoint shows the auth panel and hides the tabs and panels`, async () => {
    const harness = createAppHarness({ onTemplatesGet: () => jsonResponse({}, status) });
    await harness.flush();
    const { byId } = harness;
    assert.equal(byId.get('tab-bar').classList.contains('hidden'), false);

    await openTemplatesTab(harness);

    assert.equal(byId.get('auth-panel').classList.contains('hidden'), false);
    assert.equal(byId.get('tab-bar').classList.contains('hidden'), true);
    assert.equal(byId.get('settings-form').classList.contains('hidden'), true);
    assert.equal(byId.get('templates-panel').classList.contains('hidden'), true);
    assert.equal(byId.get('dirty-badge').classList.contains('hidden'), true);
    assert.equal(bannerLines(byId)[0], expectedTitle);
  });
}

test('after re-authenticating, the tab bar returns on the Settings tab and templates load on demand', async () => {
  let rejectTemplates = true;
  const harness = createAppHarness({
    onTemplatesGet: () => (rejectTemplates ? jsonResponse({}, 401) : jsonResponse(templatesResponse())),
  });
  await harness.flush();
  const { byId } = harness;
  await openTemplatesTab(harness);

  rejectTemplates = false;
  byId.get('auth-key-input').value = 'fresh-key';
  byId.get('auth-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(byId.get('auth-panel').classList.contains('hidden'), true);
  assert.equal(byId.get('tab-bar').classList.contains('hidden'), false);
  assert.equal(byId.get('settings-form').classList.contains('hidden'), false);
  assert.equal(byId.get('templates-panel').classList.contains('hidden'), true);

  await openTemplatesTab(harness);
  assert.equal(byId.get('template-title').value, '{embed.title}');
  assert.equal(templatesGetRequests(harness).at(-1).options.headers.get('apikey'), 'fresh-key');
});

test('a non-auth failure loading templates shows an error and retries on the next visit', async () => {
  let failNext = true;
  const harness = createAppHarness({
    onTemplatesGet: () => (failNext ? jsonResponse({ Message: 'Templates unavailable.' }, 500) : jsonResponse(templatesResponse())),
  });
  await harness.flush();
  const { byId } = harness;

  await openTemplatesTab(harness);
  assert.equal(byId.get('status-banner').classList.contains('theme-danger'), true);
  assert.deepEqual(bannerLines(byId), ['Error', 'Templates unavailable.']);

  // The editor stays hidden until a load succeeds, so it can never be used without a draft.
  assert.equal(byId.get('templates-panel').classList.contains('hidden'), true);

  failNext = false;
  byId.get('tab-settings-btn').click();
  await openTemplatesTab(harness);
  assert.equal(templatesGetRequests(harness).length, 2);
  assert.equal(byId.get('template-title').value, '{embed.title}');
  assert.equal(byId.get('templates-panel').classList.contains('hidden'), false);
});

test('Discard Changes is enabled by an invalid Raw JSON edit and unblocks leaving Raw JSON mode', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;

  byId.get('template-mode-raw-btn').click();
  assert.equal(byId.get('templates-discard-btn').disabled, true);
  fireInput(byId.get('template-raw-json'), '{ broken');
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), false);
  assert.equal(byId.get('templates-discard-btn').disabled, false);

  byId.get('template-mode-visual-btn').click();
  assert.equal(byId.get('template-raw-editor').classList.contains('hidden'), false);

  byId.get('templates-discard-btn').click();
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), true);
  assert.equal(JSON.parse(byId.get('template-raw-json').value).Title, '{embed.title}');
  assert.equal(byId.get('templates-discard-btn').disabled, true);

  byId.get('template-mode-visual-btn').click();
  assert.equal(byId.get('template-visual-editor').classList.contains('hidden'), false);
});

test('Raw JSON rejects non-boolean ShowPoster, ShowBackdrop and Inline values and keeps the draft', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;
  byId.get('template-mode-raw-btn').click();
  const card = JSON.parse(byId.get('template-raw-json').value);

  fireInput(byId.get('template-raw-json'), JSON.stringify({ ...card, ShowPoster: 'false' }));
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), false);
  assert.equal(byId.get('template-raw-error').textContent, 'ShowPoster must be true or false.');
  assert.equal(byId.get('templates-save-btn').disabled, true);
  assert.equal(byId.get('preview-poster').textContent, 'Poster');

  fireInput(byId.get('template-raw-json'), JSON.stringify({ ...card, ShowBackdrop: 0 }));
  assert.equal(byId.get('template-raw-error').textContent, 'ShowBackdrop must be true or false.');

  const badField = { ...card, Fields: [card.Fields[0], { ...card.Fields[1], Inline: 'no' }] };
  fireInput(byId.get('template-raw-json'), JSON.stringify(badField));
  assert.equal(byId.get('template-raw-error').textContent, 'Field 2 Inline must be true or false.');

  // Omitted booleans keep their defaults.
  fireInput(byId.get('template-raw-json'), '{ "Title": "Fixed", "Fields": [{ "Name": "A", "Value": "B" }] }');
  assert.equal(byId.get('template-raw-error').classList.contains('hidden'), true);
  byId.get('template-mode-visual-btn').click();
  assert.equal(byId.get('template-show-poster').checked, true);
  assert.equal(byId.get('template-field-0-inline').checked, false);
});

test('Test Webhook with a non-integer batching value shows the validation error and sends no request', async () => {
  const harness = createAppHarness();
  await harness.flush();
  const { byId } = harness;

  fireInput(byId.get('batching-window'), 'abc');
  byId.get('test-webhook-btn').click();
  await harness.flush();

  assert.equal(harness.requests.some(request => request.url.includes('PerformAction')), false);
  assert.equal(byId.get('batching-window-error').textContent, 'Enter a whole number.');
  assert.equal(byId.get('status-banner').classList.contains('theme-danger'), true);
});

test('a malformed template in the GET response is reported instead of being loaded', async () => {
  const response = templatesResponse();
  response.Templates.MovieMatched.Fields = [{ Name: 'Broken', Value: 7, Inline: true }];
  const harness = createAppHarness({ onTemplatesGet: () => jsonResponse(response) });
  await harness.flush();

  await openTemplatesTab(harness);

  assert.deepEqual(bannerLines(harness.byId), ['Error', 'Movie Matched: Fields[0] needs a text Name and Value.']);
  assert.equal(harness.byId.get('templates-save-btn').disabled, true);
});

test('token chips do not insert into the Colour field and fall back to clipboard instead', async () => {
  const copied = [];
  const harness = await createLoadedTemplatesHarness({
    navigator: { clipboard: { writeText: async text => { copied.push(text); } } },
  });
  const { byId } = harness;

  const colourInput = byId.get('template-color-text');
  colourInput.focus();
  byId.get('token-chip-series.title').click();
  await harness.flush();

  assert.equal(colourInput.value, '#57F287');
  assert.deepEqual(copied, ['{series.title}']);
});

test('Int32-overflowing batching input is blocked client-side without sending PUT', async () => {
  const harness = createAppHarness();
  await harness.flush();
  const { byId } = harness;

  fireInput(byId.get('batching-window'), '99999999999999999999');
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(harness.requests.some(request => request.method === 'PUT'), false);
  assert.equal(byId.get('batching-window-error').textContent, 'Enter a whole number.');
  assert.equal(byId.get('status-banner').classList.contains('theme-danger'), true);
});

// The page kit: save bars, the batching detail box and status toasts.
test('the settings save bar shows only while there are unsaved settings', async () => {
  const harness = createAppHarness();
  await harness.flush();
  const { byId } = harness;
  const saveBar = byId.get('settings-save-bar');

  assert.equal(saveBar.classList.contains('hidden'), true);
  fireInput(byId.get('instance-name'), 'Renamed');
  assert.equal(saveBar.classList.contains('hidden'), false);
  byId.get('discard-btn').click();
  assert.equal(saveBar.classList.contains('hidden'), true);
});

test('batching settings show only while batching is on', async () => {
  const off = createAppHarness();
  await off.flush();
  const detail = off.byId.get('batching-detail');
  assert.equal(detail.classList.contains('hidden'), true);

  off.byId.get('batching-enabled').checked = true;
  off.byId.get('batching-enabled').dispatchEvent({ type: 'change' });
  assert.equal(detail.classList.contains('hidden'), false);
  assert.equal(off.byId.get('settings-save-bar').classList.contains('hidden'), false);

  const config = defaultConfig();
  config.Batching.Enabled = true;
  const on = createAppHarness({ config });
  await on.flush();
  assert.equal(on.byId.get('batching-detail').classList.contains('hidden'), false);
});

test('the templates save bar shows only while there are template changes to save or discard', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;
  const saveBar = byId.get('templates-save-bar');

  assert.equal(saveBar.classList.contains('hidden'), true);
  fireInput(byId.get('template-title'), 'Edited');
  assert.equal(saveBar.classList.contains('hidden'), false);
  byId.get('templates-discard-btn').click();
  assert.equal(saveBar.classList.contains('hidden'), true);
});

test('a success toast closes on its own; a problem stays until it is closed', async () => {
  const saved = await createLoadedTemplatesHarness();
  fireInput(saved.byId.get('template-title'), 'Edited');
  saved.byId.get('templates-save-btn').click();
  await saved.flush();

  const toast = saved.byId.get('status-banner');
  assert.equal(toast.classList.contains('theme-important'), true);
  const autoClose = saved.timers.find(timer => timer.delayMs === 4000);
  assert.ok(autoClose, 'a success toast schedules its own close');
  autoClose.callback();
  assert.equal(toast.classList.contains('hidden'), true);

  const failed = await createLoadedTemplatesHarness({
    onTemplatesPut: () => jsonResponse({ Errors: { Body: ['Request body must not exceed 65536 bytes.'] } }, 413),
  });
  fireInput(failed.byId.get('template-title'), 'Edited');
  failed.byId.get('templates-save-btn').click();
  await failed.flush();

  const problem = failed.byId.get('status-banner');
  assert.equal(problem.classList.contains('theme-danger'), true);
  assert.equal(failed.timers.some(timer => timer.delayMs === 4000), false);
  problem.children.find(child => child.classList.contains('metia-toast-close')).click();
  assert.equal(problem.classList.contains('hidden'), true);
});

test('an embedded page keeps its save bar and toasts inside the part of the frame Shoko shows', () => {
  // Shoko makes the frame as tall as its settings menu, so its own scroller can hide the frame's bottom.
  const scrollListeners = [];
  const scroller = {
    parentElement: null,
    getBoundingClientRect: () => ({ top: 120, bottom: 865 }),
    addEventListener: (type, fn) => scrollListeners.push(fn),
  };
  let frameBox = { top: 155, bottom: 1042 };
  const frame = { style: {}, parentElement: { parentElement: scroller }, getBoundingClientRect: () => frameBox };
  const parentWindow = {
    innerHeight: 900,
    document: { body: { className: 'theme-shoko-gray' }, styleSheets: [], querySelector: () => null, getElementById: () => null },
    getComputedStyle: element => ({ overflowY: element === scroller ? 'auto' : 'visible', getPropertyValue: () => '' }),
    addEventListener() {},
  };
  const harness = createHarness({ parentWindow, frameElement: frame });
  const root = harness.documentElement.style;

  assert.equal(root.getPropertyValue('--tjk-frame-hidden-top'), '0px');
  assert.equal(root.getPropertyValue('--tjk-frame-hidden-bottom'), '177px');

  // Scrolling Shoko's page down moves the frame up: its top hides and its bottom shows.
  frameBox = { top: 0, bottom: 887 };
  scrollListeners.forEach(fn => fn());
  assert.equal(root.getPropertyValue('--tjk-frame-hidden-top'), '120px');
  assert.equal(root.getPropertyValue('--tjk-frame-hidden-bottom'), '22px');
  // The frame keeps the height Shoko gives it.
  assert.equal(frame.style.height, undefined);
});

test('a success toast waits while the pointer rests on it', async () => {
  const harness = await createLoadedTemplatesHarness();
  const { byId } = harness;
  fireInput(byId.get('template-title'), 'Edited');
  byId.get('templates-save-btn').click();
  await harness.flush();

  const toast = byId.get('status-banner');
  const scheduled = harness.timers.filter(timer => timer.delayMs === 4000).length;
  toast.dispatchEvent({ type: 'mouseenter' });
  toast.dispatchEvent({ type: 'mouseleave' });
  const resumed = harness.timers.filter(timer => timer.delayMs > 0 && timer.delayMs <= 4000);
  assert.equal(resumed.length, scheduled + 1, 'leaving the toast schedules the rest of its countdown');
  resumed.at(-1).callback();
  assert.equal(toast.classList.contains('hidden'), true);
});

test('behaviour controls follow match policy and save only the behaviour group', async () => {
  let payload;
  const harness = createAppHarness({ sessionApiKey: 'admin', onBehaviourPut: body => {
    payload = body;
    return jsonResponse({ NotificationBehaviour: body, RestartRequired: true });
  } });
  await harness.flush();
  const el = id => harness.byId.get(id);
  assert.equal(el('behaviour-policy').value, 'NewImportsAndResolved');
  assert.equal(el('behaviour-protect').checked, true);
  assert.equal(el('behaviour-legacy-field').classList.contains('hidden'), true);

  fireInput(el('behaviour-policy'), 'LegacyAgeFilter');
  assert.equal(el('behaviour-legacy-field').classList.contains('hidden'), false);
  assert.equal(el('behaviour-corrections-field').classList.contains('hidden'), true);
  fireInput(el('behaviour-legacy'), '45');
  assert.equal(el('settings-save-bar').classList.contains('hidden'), false);
  el('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();
  assert.equal(payload.LegacyWindowMinutes, 45);
  assert.equal(payload.MatchPolicy, 'LegacyAgeFilter');
  assert.equal(Object.keys(payload).length, 9);
  assert.equal(el('save-btn').disabled, true);
  assert.equal(el('settings-save-bar').classList.contains('hidden'), true);
});

test('history actions require confirmation and cancellation sends no request', async () => {
  const calls = [];
  const harness = createAppHarness({ sessionApiKey: 'admin', onHistoryAction: (url, body) => {
    calls.push([url, body]);
    return jsonResponse({ Completed: true });
  } });
  await harness.flush();
  const click = id => harness.byId.get(id).dispatchEvent({ type: 'click' });
  click('history-reset');
  click('history-cancel');
  assert.equal(calls.length, 0);
  click('history-clear-delivery');
  assert.equal(calls.length, 0);
  click('history-confirm');
  await harness.flush();
  assert.equal(calls.length, 1);
  assert.ok(calls[0][0].endsWith('/History/clear-delivery'));
  assert.deepEqual(calls[0][1], { Confirm: true });
});

test('the sticky settings bar discards Behaviour and saves mixed edits in one request', async () => {
  const writes = [];
  const config = defaultConfig();
  const harness = createAppHarness({ sessionApiKey: 'admin', config, onConfigPut: body => {
    writes.push(body);
    Object.assign(config, body);
    return jsonResponse({});
  } });
  await harness.flush();
  const el = id => harness.byId.get(id);
  fireInput(el('behaviour-policy'), 'NewImportsOnly');
  el('discard-btn').dispatchEvent({ type: 'click' });
  assert.equal(el('behaviour-policy').value, 'NewImportsAndResolved');
  assert.equal(el('settings-save-bar').classList.contains('hidden'), true);

  fireInput(el('behaviour-policy'), 'NewImportsOnly');
  fireInput(el('instance-name'), 'Review instance');
  el('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();
  assert.equal(writes.length, 1);
  assert.equal(writes[0].NotificationBehaviour.MatchPolicy, 'NewImportsOnly');
  assert.equal(writes[0].InstanceName, 'Review instance');
  assert.equal(el('settings-save-bar').classList.contains('hidden'), true);
});
