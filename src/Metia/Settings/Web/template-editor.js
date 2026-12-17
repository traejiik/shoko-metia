const TEMPLATES_PATH = '/Plugin/Metia/Templates';
const TEMPLATE_CARDS = [
  { key: 'EpisodeMatched', label: 'Episode Matched' },
  { key: 'MovieMatched', label: 'Movie Matched' },
  { key: 'EpisodesBatched', label: 'Episodes Batched' },
  { key: 'SeriesAdded', label: 'Series Added' },
  { key: 'ManualInteractionNeeded', label: 'Manual Interaction Needed', hasArtwork: false }
];
const MAX_TEMPLATE_FIELDS = 25;
const TOKEN_GROUPS = [
  { title: 'Embed', tokens: ['embed.title', 'embed.status', 'embed.url'] },
  { title: 'Series', tokens: ['series.title', 'series.year', 'series.type', 'series.overview', 'series.rating', 'series.genres'] },
  {
    title: 'Episode & TMDB',
    tokens: ['episode.code', 'episode.title', 'episode.overview', 'episode.air_date', 'tmdb.season', 'tmdb.episode', 'tmdb.season_padded', 'tmdb.episode_padded']
  },
  { title: 'Batch', tokens: ['batch.title', 'batch.count', 'batch.episodes', 'batch.total_size', 'batch.groups', 'batch.qualities'] },
  {
    title: 'Media',
    tokens: ['media.source', 'media.resolution', 'media.hdr', 'media.quality', 'media.video_codec', 'media.audio_codec', 'media.audio_channels', 'media.codecs', 'media.languages', 'media.subtitles']
  },
  {
    title: 'Release & File',
    tokens: ['release.group', 'release.provider', 'release.filename', 'release.code_block', 'file.name', 'file.path', 'file.size', 'file.ed2k']
  },
  { title: 'Links & Errors', tokens: ['links', 'link.anidb', 'link.tmdb', 'link.mal', 'link.imdb', 'error.message'] }
];
const TOKEN_COPIED_FEEDBACK_MS = 1200;
const TOKEN_PATTERN = /\{([a-zA-Z0-9._-]+)\}/g;
const SAFE_LINK_PATTERN = /^https?:\/\//i;
// Same image as MetiaConfiguration.DefaultAvatarUrl, which a test keeps in step.
const DEFAULT_AVATAR_URL = 'https://wsrv.nl/?url=raw.githubusercontent.com%2FShokoAnime%2FShokoServer%2Ffc4bbfa183280094060ed3a4d763098be5fccdfc%2Ficon.png&cx=6&cy=6&cw=116&ch=116&output=png';
const DEFAULT_SENDER_NAME = 'Metia';
// The Discord subset the preview renders: code blocks, masked links, bare links, bold, underline, strikethrough,
// italics and inline code.
const MARKDOWN_PATTERN = /```(?:[a-z0-9]*\n)?([\s\S]*?)```|\[([^\]\n]+)\]\((https?:\/\/[^\s)]+)\)|(https?:\/\/[^\s<]+[^\s<.,:;"')\]])|\*\*([^\n]+?)\*\*|__([^\n]+?)__|~~([^\n]+?)~~|\*([^*\n]+)\*|`([^`\n]+)`/g;
// Discord embed limits, as enforced by TemplateRenderer.
const MAX_EMBED_TITLE_LENGTH = 256;
const MAX_EMBED_DESCRIPTION_LENGTH = 4096;
const MAX_EMBED_FIELD_NAME_LENGTH = 256;
const MAX_EMBED_FIELD_VALUE_LENGTH = 1024;
function fieldElementId(index, part) {
  return `template-field-${index}-${part}`;
}

function isTemplatesDirty() {
  const templates = state.templates;
  return templates.loaded && JSON.stringify(templates.draft) !== templates.cleanSnapshot;
}

/** The header badge covers both tabs so unsaved work on the hidden tab is never forgotten. */
function readNullableText(value, name) {
  if (value === undefined || value === null) return null;
  if (typeof value !== 'string') throw new Error(`${name} must be a string or null.`);
  return value;
}

/** Accepts the numeric colours the server may emit and returns them as `#RRGGBB`. */
function readColor(value) {
  if (typeof value !== 'number') return readNullableText(value, 'Color');
  if (!Number.isInteger(value)) throw new Error('Color must be a string, a whole number or null.');
  return value >= 0 && value <= 0xFFFFFF ? formatHexColour(value).toUpperCase() : String(value);
}

/** Returns `fallback` when the value is absent; anything else must be a real boolean (so `"false"` is rejected). */
function readBoolean(value, fallback, name) {
  if (value === undefined) return fallback;
  if (typeof value !== 'boolean') throw new Error(`${name} must be true or false.`);
  return value;
}

/**
 * Validates the raw `Fields` array.
 * @param {*} rawFields Value of the card's `Fields` key (undefined means no fields).
 * @returns {TemplateField[]} Canonical fields; throws an Error with a readable message when malformed.
 */
function readFields(rawFields) {
  if (rawFields === undefined) return [];
  if (!Array.isArray(rawFields)) throw new Error('Fields must be an array.');
  return rawFields.map((field, index) => {
    if (!field || typeof field !== 'object' || Array.isArray(field)) {
      throw new Error(`Fields[${index}] must be an object.`);
    }
    if (typeof field.Name !== 'string' || typeof field.Value !== 'string') {
      throw new Error(`Fields[${index}] needs a text Name and Value.`);
    }
    return { Name: field.Name, Value: field.Value, Inline: readBoolean(field.Inline, false, `Field ${index + 1} Inline`) };
  });
}

/**
 * Validates one raw card and returns it in the canonical shape (unknown keys dropped, missing keys defaulted).
 * @param {*} raw Parsed JSON for one card.
 * @returns {TemplateCard} The canonical card; throws an Error with a readable message when malformed.
 */
function normaliseTemplate(raw) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) throw new Error('A template must be a JSON object.');
  return {
    Title: readNullableText(raw.Title, 'Title'),
    Description: readNullableText(raw.Description, 'Description'),
    Color: readColor(raw.Color),
    ShowPoster: readBoolean(raw.ShowPoster, true, 'ShowPoster'),
    ShowBackdrop: readBoolean(raw.ShowBackdrop, true, 'ShowBackdrop'),
    Fields: readFields(raw.Fields)
  };
}

function normaliseTemplateSet(rawSet) {
  if (!rawSet || typeof rawSet !== 'object') throw new Error('The server returned no templates.');
  const templateSet = {};
  for (const card of TEMPLATE_CARDS) {
    try {
      templateSet[card.key] = normaliseTemplate(rawSet[card.key]);
    } catch (err) {
      throw new Error(`${card.label}: ${err.message}`);
    }
  }
  return templateSet;
}

function cloneTemplateSet(templateSet) {
  return JSON.parse(JSON.stringify(templateSet));
}

/** Makes the draft an exact copy of the saved set and refreshes every template view. */
function resetDraftFromSaved() {
  const templates = state.templates;
  templates.draft = cloneTemplateSet(templates.saved);
  templates.cleanSnapshot = JSON.stringify(templates.draft);
  setRawError(null);
  refreshTemplateEditors();
}

function activeDraft() {
  return state.templates.draft[state.templates.activeCard];
}

/** Whether the active card can ever carry a poster or backdrop (absent `hasArtwork` means it can). */
function activeCardHasArtwork() {
  const card = TEMPLATE_CARDS.find((candidate) => candidate.key === state.templates.activeCard);
  return !card || card.hasArtwork !== false;
}

function activeCardJson() {
  return JSON.stringify(activeDraft(), null, 2);
}

function refreshTemplateEditors() {
  renderTemplateEditor();
  if (state.templates.mode === 'raw') els.templateRawJson.value = activeCardJson();
  renderPreview();
  updateTemplatesControls();
}

// ---- Token reference --------------------------------------------------------------------------------------

function renderTokenChips() {
  const fragment = document.createDocumentFragment();
  for (const group of TOKEN_GROUPS) {
    const groupElement = document.createElement('div');
    const heading = document.createElement('h3');
    heading.className = 'token-group-title';
    heading.textContent = group.title;

    const chipList = document.createElement('div');
    chipList.className = 'token-chip-list';
    for (const token of group.tokens) {
      const chip = document.createElement('button');
      chip.type = 'button';
      chip.className = 'token-chip';
      chip.id = `token-chip-${token}`;
      chip.dataset.token = token;
      chip.textContent = `{${token}}`;
      chip.addEventListener('click', () => onTokenChipClick(chip));
      chipList.appendChild(chip);
    }

    groupElement.append(heading, chipList);
    fragment.appendChild(groupElement);
  }
  els.tokenGroups.replaceChildren(fragment);
}

function trackLastFocusedInput(input) {
  input.addEventListener('focus', () => {
    state.templates.lastFocusedInput = input;
  });
}

/**
 * Replaces the current selection (or appends when there is none) and lets the normal input handler update the draft.
 * @param {HTMLInputElement|HTMLTextAreaElement} input Target text control.
 * @param {string} tokenText Token including braces, e.g. `{series.title}`.
 */
function insertTokenAtCaret(input, tokenText) {
  const value = input.value;
  const start = input.selectionStart === null ? value.length : input.selectionStart;
  const end = input.selectionEnd === null ? value.length : input.selectionEnd;
  input.value = value.slice(0, start) + tokenText + value.slice(end);
  const caret = start + tokenText.length;
  input.setSelectionRange(caret, caret);
  input.focus();
  input.dispatchEvent(new Event('input', { bubbles: true }));
}

async function copyTokenToClipboard(chip, tokenText) {
  try {
    if (!navigator.clipboard || typeof navigator.clipboard.writeText !== 'function') {
      throw new Error('The clipboard is not available in this context.');
    }
    await navigator.clipboard.writeText(tokenText);
  } catch (err) {
    console.debug('Unable to copy token to the clipboard:', err);
    showBanner('Warning', null, ["Couldn't copy the token to the clipboard. Click a template field first, then choose a token."]);
    return;
  }
  chip.textContent = 'Copied!';
  setTimeout(() => {
    chip.textContent = tokenText;
  }, TOKEN_COPIED_FEEDBACK_MS);
}

function onTokenChipClick(chip) {
  const tokenText = `{${chip.dataset.token}}`;
  const target = state.templates.lastFocusedInput;
  if (target && !target.disabled) {
    insertTokenAtCaret(target, tokenText);
  } else {
    copyTokenToClipboard(chip, tokenText);
  }
}

// ---- Raw JSON mode ----------------------------------------------------------------------------------------

function setRawError(message) {
  state.templates.rawError = message;
  els.templateRawError.textContent = message === null ? '' : message;
  els.templateRawError.classList.toggle('hidden', message === null);
}

/** Returns true (after warning) when an invalid Raw JSON edit must be fixed before navigating away. */
function refuseWhileRawInvalid() {
  if (state.templates.rawError === null) return false;
  showBanner('Warning', null, ['Fix the JSON error before leaving Raw JSON mode.']);
  return true;
}

function renderEditorMode() {
  const rawMode = state.templates.mode === 'raw';
  els.templateVisualEditor.classList.toggle('hidden', rawMode);
  els.templateRawEditor.classList.toggle('hidden', !rawMode);
  els.templateModeVisualBtn.setAttribute('aria-pressed', String(!rawMode));
  els.templateModeRawBtn.setAttribute('aria-pressed', String(rawMode));
  if (rawMode) {
    els.templateRawJson.value = activeCardJson();
  } else {
    renderTemplateEditor();
  }
}

function setEditorMode(mode) {
  const templates = state.templates;
  if (!templates.loaded || mode === templates.mode || refuseWhileRawInvalid()) return;
  templates.mode = mode;
  templates.lastFocusedInput = null;
  renderEditorMode();
}

/** Applies a Raw JSON edit to the draft; invalid JSON keeps the last valid draft and blocks saving. */
function applyRawJsonEdit() {
  try {
    state.templates.draft[state.templates.activeCard] = normaliseTemplate(JSON.parse(els.templateRawJson.value));
    setRawError(null);
  } catch (err) {
    setRawError(err.message);
  }
  onTemplateEdited();
}

// ---- Colour helpers (mirror TemplateRenderer.ParseColor) --------------------------------------------------

function parseHexRgb(hex) {
  const expanded = hex.length === 3 ? hex.split('').map((digit) => digit + digit).join('') : hex;
  return /^[0-9a-fA-F]{6}$/.test(expanded) ? parseInt(expanded, 16) : null;
}

/**
 * Parses `#RGB`, `#RRGGBB`, `0x…`, bare six-digit hex or a decimal integer like the server does.
 * @param {*} rawColor Colour text from the template.
 * @returns {number|null} RGB integer (0..0xFFFFFF), or null when the server would not accept it.
 */
function parseColor(rawColor) {
  if (typeof rawColor !== 'string') return null;
  const text = rawColor.trim();
  if (text === '') return null;
  if (text.startsWith('#')) return parseHexRgb(text.slice(1));
  if (/^0x/i.test(text)) return parseHexRgb(text.slice(2));
  if (text.length === 6) {
    const hexColor = parseHexRgb(text);
    if (hexColor !== null) return hexColor;
  }
  if (/^[+-]?\d+$/.test(text)) {
    const numeric = parseInt(text, 10);
    if (numeric >= 0 && numeric <= 0xFFFFFF) return numeric;
  }
  return null;
}

/**
 * @param {number} rgb RGB integer (0..0xFFFFFF).
 * @returns {string} Lower-case `#rrggbb`, the form `<input type="color">` requires.
 */
function formatHexColour(rgb) {
  return `#${rgb.toString(16).padStart(6, '0')}`;
}

// ---- Visual editor ----------------------------------------------------------------------------------------

function populateCardSelect() {
  // Alphabetical by label for scanning; TEMPLATE_CARDS keeps the templates.json order.
  const cardsByLabel = [...TEMPLATE_CARDS].sort((a, b) => a.label.localeCompare(b.label));
  for (const card of cardsByLabel) {
    const option = document.createElement('option');
    option.value = card.key;
    option.textContent = card.label;
    els.templateCardSelect.appendChild(option);
  }
  els.templateCardSelect.value = state.templates.activeCard;
}

/** Rebuilds every visual input from the active card. Only call on structural changes, never while typing. */
function renderTemplateEditor() {
  const template = activeDraft();
  els.templateCardSelect.value = state.templates.activeCard;
  // Raw JSON edits one card at a time, so its label names that card.
  const card = TEMPLATE_CARDS.find(entry => entry.key === state.templates.activeCard);
  els.templateRawLabel.textContent = `${card ? card.label : 'Card'} JSON`;
  els.templateTitle.value = template.Title === null ? '' : template.Title;
  els.templateDescription.value = template.Description === null ? '' : template.Description;
  els.templateColorText.value = template.Color === null ? '' : template.Color;
  const rgb = parseColor(template.Color);
  els.templateColorPicker.value = rgb === null ? '#000000' : formatHexColour(rgb);
  els.templateShowPoster.checked = template.ShowPoster;
  els.templateShowBackdrop.checked = template.ShowBackdrop;
  applyArtworkState();
  renderFieldList();
}

/** Cards without artwork (a failed match has no series) lock the poster/backdrop toggles and explain why. */
function applyArtworkState() {
  const artwork = activeCardHasArtwork();
  els.templateShowPoster.disabled = !artwork || state.busy;
  els.templateShowBackdrop.disabled = !artwork || state.busy;
  els.templateArtworkNote.classList.toggle('hidden', artwork);
}

function createFieldTextInput(index, part, placeholder, initialValue, applyValue) {
  const input = document.createElement('input');
  input.type = 'text';
  input.className = 'metia-input';
  input.id = fieldElementId(index, part);
  input.placeholder = placeholder;
  input.value = initialValue;
  input.dataset.fieldInput = 'true';
  input.setAttribute('aria-label', `Field ${index + 1} ${part}`);
  trackLastFocusedInput(input);
  input.addEventListener('input', () => {
    applyValue(input.value);
    onTemplateEdited();
  });
  return input;
}

/** Icon-only row button: the icon comes from CSS by `data-icon`, the name from `aria-label` and the tooltip. */
function createFieldButton(index, action, text, ariaLabel, onClick) {
  const button = document.createElement('button');
  button.type = 'button';
  button.id = fieldElementId(index, action);
  button.className = 'icon-btn';
  button.dataset.icon = action;
  button.title = text;
  button.setAttribute('aria-label', ariaLabel);
  button.addEventListener('click', onClick);
  return button;
}

function createFieldRow(field, index) {
  const row = document.createElement('div');
  row.className = 'field-row';

  const nameInput = createFieldTextInput(index, 'name', 'Name', field.Name, (value) => {
    activeDraft().Fields[index].Name = value;
  });
  const valueInput = createFieldTextInput(index, 'value', 'Value', field.Value, (value) => {
    activeDraft().Fields[index].Value = value;
  });

  const inlineLabel = document.createElement('label');
  inlineLabel.className = 'check-label';
  inlineLabel.htmlFor = fieldElementId(index, 'inline');
  const inlineCheckbox = document.createElement('input');
  inlineCheckbox.type = 'checkbox';
  inlineCheckbox.className = 'metia-switch';
  inlineCheckbox.setAttribute('role', 'switch');
  inlineCheckbox.id = fieldElementId(index, 'inline');
  inlineCheckbox.checked = field.Inline;
  inlineCheckbox.addEventListener('change', () => {
    activeDraft().Fields[index].Inline = inlineCheckbox.checked;
    onTemplateEdited();
  });
  const inlineText = document.createElement('span');
  inlineText.textContent = 'Inline';
  inlineLabel.append(inlineCheckbox, inlineText);

  const actions = document.createElement('div');
  actions.className = 'field-row-actions';
  actions.append(
    inlineLabel,
    createFieldButton(index, 'up', 'Move Up', `Move field ${index + 1} up`, () => moveField(index, -1)),
    createFieldButton(index, 'down', 'Move Down', `Move field ${index + 1} down`, () => moveField(index, 1)),
    createFieldButton(index, 'remove', 'Remove', `Remove field ${index + 1}`, () => removeField(index))
  );

  row.append(nameInput, valueInput, actions);
  return row;
}

/** Rebuilds the field rows from the active card. Structural changes only; typing must never call this. */
function renderFieldList() {
  const fields = activeDraft().Fields;
  const lastFocused = state.templates.lastFocusedInput;
  if (lastFocused && lastFocused.dataset.fieldInput) state.templates.lastFocusedInput = null;
  const fragment = document.createDocumentFragment();
  fields.forEach((field, index) => fragment.appendChild(createFieldRow(field, index)));
  els.templateFieldsList.replaceChildren(fragment);
  updateFieldControls();
}

/** Keeps the count, Add, Move Up and Move Down states in line with the field list. */
function updateFieldControls() {
  if (!state.templates.loaded) return;
  const fieldCount = activeDraft().Fields.length;
  els.templateFieldCount.textContent = `${fieldCount} / ${MAX_TEMPLATE_FIELDS}`;
  els.templateAddFieldBtn.disabled = state.busy || fieldCount >= MAX_TEMPLATE_FIELDS;
  for (let index = 0; index < fieldCount; index += 1) {
    document.getElementById(fieldElementId(index, 'up')).disabled = state.busy || index === 0;
    document.getElementById(fieldElementId(index, 'down')).disabled = state.busy || index === fieldCount - 1;
  }
}

function commitFieldStructureChange() {
  renderFieldList();
  onTemplateEdited();
}

function addField() {
  const fields = activeDraft().Fields;
  if (fields.length >= MAX_TEMPLATE_FIELDS) return;
  fields.push({ Name: '', Value: '', Inline: true });
  commitFieldStructureChange();
  document.getElementById(fieldElementId(fields.length - 1, 'name')).focus();
}

function removeField(index) {
  activeDraft().Fields.splice(index, 1);
  commitFieldStructureChange();
}

function moveField(index, offset) {
  const fields = activeDraft().Fields;
  const target = index + offset;
  if (target < 0 || target >= fields.length) return;
  [fields[index], fields[target]] = [fields[target], fields[index]];
  commitFieldStructureChange();
  // Keep keyboard focus on the moved row, falling back to the opposite button when the row hit an end.
  const preferred = document.getElementById(fieldElementId(target, offset < 0 ? 'up' : 'down'));
  const fallback = document.getElementById(fieldElementId(target, offset < 0 ? 'down' : 'up'));
  (preferred.disabled ? fallback : preferred).focus();
}

/** Called after every draft edit: updates preview and dirty state without re-rendering the inputs being typed in. */
function onTemplateEdited() {
  renderPreview();
  updateTemplatesControls();
}

function wireVisualEditorInputs() {
  els.templateTitle.addEventListener('input', () => {
    activeDraft().Title = els.templateTitle.value === '' ? null : els.templateTitle.value;
    onTemplateEdited();
  });

  els.templateDescription.addEventListener('input', () => {
    activeDraft().Description = els.templateDescription.value === '' ? null : els.templateDescription.value;
    onTemplateEdited();
  });

  els.templateColorPicker.addEventListener('input', () => {
    const pickedColour = els.templateColorPicker.value.toUpperCase();
    els.templateColorText.value = pickedColour;
    activeDraft().Color = pickedColour;
    onTemplateEdited();
  });

  els.templateColorText.addEventListener('input', () => {
    const typedColour = els.templateColorText.value.trim();
    activeDraft().Color = typedColour === '' ? null : typedColour;
    const rgb = parseColor(typedColour);
    if (rgb !== null) els.templateColorPicker.value = formatHexColour(rgb);
    onTemplateEdited();
  });

  els.templateShowPoster.addEventListener('change', () => {
    activeDraft().ShowPoster = els.templateShowPoster.checked;
    onTemplateEdited();
  });

  els.templateShowBackdrop.addEventListener('change', () => {
    activeDraft().ShowBackdrop = els.templateShowBackdrop.checked;
    onTemplateEdited();
  });
}

// ---- Live preview -----------------------------------------------------------------------------------------

/** Creates a preview element; text is always assigned via textContent so template input is never parsed as markup. */
function createPreviewElement(tag, className, id, text) {
  const element = document.createElement(tag);
  element.className = className;
  if (id) element.id = id;
  if (text !== undefined) element.textContent = text;
  return element;
}

/** "Today at 4:52 PM" in the viewer's locale, as Discord labels a message sent just now. */
function formatDiscordTime(date) {
  return `Today at ${date.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}`;
}

/** The webhook's sender, as DiscordWebhookClient sends it: the configured name and avatar, else Metia and the Shoko logo. */
function previewSender() {
  const avatar = els.avatarUrl.value.trim();
  return {
    name: els.senderName.value.trim() || DEFAULT_SENDER_NAME,
    avatarUrl: SAFE_LINK_PATTERN.test(avatar) ? avatar : DEFAULT_AVATAR_URL
  };
}

function createPreviewImage(className, src) {
  const image = document.createElement('img');
  image.className = className;
  image.alt = '';
  image.src = src;
  // A broken URL leaves the plain circle behind rather than the browser's broken-image icon.
  image.addEventListener('error', () => image.removeAttribute('src'));
  return image;
}

/**
 * Rebuilds the preview as the Discord message a webhook would post: sender avatar, name, APP tag and time,
 * then the embed from the active draft card and its sample tokens (empty until templates load).
 */
function renderPreview() {
  const templates = state.templates;
  if (!templates.loaded) {
    els.embedPreview.replaceChildren();
    return;
  }
  const sample = templates.serverEventPreviews[els.previewSource.value];
  const template = sample ? {
    Title: sample.title,
    Description: sample.description,
    Color: formatHexColour(sample.color),
    Fields: (sample.fields || []).map(field => ({ Name: field.name, Value: field.value, Inline: field.inline }))
  } : activeDraft();
  const tokens = sample ? {} : templates.sampleTokens[templates.activeCard] || {};
  const sender = previewSender();
  const time = formatDiscordTime(new Date());

  const message = createPreviewElement('div', 'dc-message');
  const body = createPreviewElement('div', 'dc-message-body');
  const header = createPreviewElement('div', 'dc-header');
  header.append(
    createPreviewElement('span', 'dc-username', 'preview-username', sender.name),
    createPreviewElement('span', 'dc-app-tag', '', 'APP'),
    createPreviewElement('span', 'dc-time', '', time)
  );
  body.append(header, createPreviewEmbed(template, tokens, time, !sample && activeCardHasArtwork()));
  message.append(createPreviewImage('dc-avatar', sender.avatarUrl), body);
  els.embedPreview.replaceChildren(message);
}

function createPreviewEmbed(template, tokens, time, artwork) {
  const showPoster = artwork && template.ShowPoster;
  const showBackdrop = artwork && template.ShowBackdrop;
  const embed = createPreviewElement('div', showPoster ? 'dc-embed has-poster' : 'dc-embed', 'preview-embed');
  const rgb = parseColor(template.Color);
  // Discord's embed bar is part of the reproduction, so this is the one coloured side border on the page.
  embed.style.borderLeftColor = rgb === null ? 'var(--dc-embed-bar)' : formatHexColour(rgb);

  const content = createPreviewElement('div', 'dc-embed-content');
  const author = createPreviewElement('div', 'dc-embed-author');
  author.append(
    createPreviewImage('dc-embed-author-icon', `${state.apiBase}/Plugin/Metia/Settings/metia-symbol-small.png`),
    createPreviewElement('span', '', 'preview-author', els.instanceName.value.trim() || 'Metia')
  );
  content.append(author);

  const title = truncateText(renderTemplateText(template.Title, tokens).text, MAX_EMBED_TITLE_LENGTH);
  if (title.trim() !== '') content.append(createPreviewTitle(title, tokens['embed.url']));

  const description = truncateText(renderTemplateText(template.Description, tokens).text, MAX_EMBED_DESCRIPTION_LENGTH);
  if (description.trim() !== '') {
    content.append(createMarkdownElement('div', 'dc-embed-description', 'preview-description', description));
  }

  // shortcut: preview skips Discord's 6000-char total embed budget, upgrade if users report mismatches
  content.append(createPreviewFields(template.Fields, tokens));

  const grid = createPreviewElement('div', 'dc-embed-grid');
  grid.append(content);
  if (showPoster) grid.append(createPreviewElement('div', 'dc-media dc-thumbnail', 'preview-poster', 'Poster'));
  embed.append(grid);
  if (showBackdrop) embed.append(createPreviewElement('div', 'dc-media dc-image', 'preview-backdrop', 'Backdrop'));

  const footer = createPreviewElement('div', 'dc-embed-footer');
  footer.append(
    createPreviewElement('span', '', 'preview-footer', 'Metia'),
    createPreviewElement('span', 'dc-footer-separator', '', '\u2022'),
    createPreviewElement('span', '', '', time)
  );
  embed.append(footer);
  return embed;
}

/**
 * Creates an element showing text with the Discord markdown in MARKDOWN_PATTERN. Text without any stays a plain
 * textContent; markdown becomes DOM nodes, never parsed HTML, and links only ever point at http(s) URLs.
 */
function createMarkdownElement(tag, className, id, text) {
  // search() ignores lastIndex; test() on this global pattern would move it and make matchAll skip a match.
  if (text.search(MARKDOWN_PATTERN) === -1) return createPreviewElement(tag, className, id, text);
  const element = createPreviewElement(tag, className, id);
  appendMarkdown(element, text);
  return element;
}

function appendMarkdown(parent, text) {
  let position = 0;
  for (const match of text.matchAll(MARKDOWN_PATTERN)) {
    if (match.index > position) parent.append(text.slice(position, match.index));
    position = match.index + match[0].length;
    const [, codeBlock, linkText, linkUrl, bareUrl, bold, underline, strike, italic, code] = match;
    if (codeBlock !== undefined) {
      const block = createPreviewElement('pre', '');
      block.append(createPreviewElement('code', '', '', codeBlock.replace(/\n$/, '')));
      parent.append(block);
    } else if (linkText !== undefined || bareUrl !== undefined) {
      const link = createPreviewElement('a', '', '', linkText ?? bareUrl);
      link.setAttribute('href', linkUrl ?? bareUrl);
      link.setAttribute('target', '_blank');
      link.setAttribute('rel', 'noopener noreferrer');
      parent.append(link);
    } else if (code !== undefined) {
      parent.append(createPreviewElement('code', '', '', code));
    } else {
      const [inner, wrapperTag] = bold !== undefined ? [bold, 'strong']
        : underline !== undefined ? [underline, 'u']
          : strike !== undefined ? [strike, 's']
            : [italic, 'em'];
      const wrapper = createPreviewElement(wrapperTag, '');
      appendMarkdown(wrapper, inner);
      parent.append(wrapper);
    }
  }
  if (position < text.length) parent.append(text.slice(position));
}

/**
 * Matches TemplateRenderer.Truncate: cut to the limit and end with an ellipsis.
 * @param {string} text Text to shorten.
 * @param {number} maxLength Maximum length of the result.
 * @returns {string} The text, or its truncated form.
 */
function truncateText(text, maxLength) {
  if (text.length <= maxLength) return text;
  return maxLength <= 3 ? text.slice(0, maxLength) : `${text.slice(0, maxLength - 3)}...`;
}

/** The title becomes a link only for an http(s) URL, so a template can never produce a script URL. */
function createPreviewTitle(titleText, embedUrl) {
  const url = typeof embedUrl === 'string' ? embedUrl.trim() : '';
  if (!SAFE_LINK_PATTERN.test(url)) return createPreviewElement('div', 'dc-embed-title', 'preview-title', titleText);

  const link = createPreviewElement('a', 'dc-embed-title', 'preview-title', titleText);
  link.setAttribute('href', url);
  link.setAttribute('target', '_blank');
  link.setAttribute('rel', 'noopener noreferrer');
  return link;
}

/** Mirrors TemplateRenderer: drop blank fields and fields whose tokens all resolved empty, cap at 25. */
function createPreviewFields(fields, tokens) {
  const container = createPreviewElement('div', 'dc-fields', 'preview-fields');
  for (const field of fields) {
    if (container.children.length >= MAX_TEMPLATE_FIELDS) break;
    const name = renderTemplateText(field.Name, tokens);
    const value = renderTemplateText(field.Value, tokens);
    if (name.text.trim() === '' || value.text.trim() === '') continue;
    if (value.tokenCount > 0 && value.resolvedCount === 0) continue;
    if (name.tokenCount > 0 && name.resolvedCount === 0) continue;

    const element = createPreviewElement('div', field.Inline ? 'dc-field inline' : 'dc-field');
    element.append(
      createPreviewElement('div', 'dc-field-name', '', truncateText(name.text, MAX_EMBED_FIELD_NAME_LENGTH)),
      createMarkdownElement('div', 'dc-field-value', '', truncateText(value.text, MAX_EMBED_FIELD_VALUE_LENGTH))
    );
    container.append(element);
  }
  return container;
}

/**
 * Substitutes `{token}` placeholders from the sample tokens (missing or null tokens render as empty).
 * @param {string|null} template Template text.
 * @param {Object<string, string|null>} tokens Sample token values keyed by token name.
 * @returns {{text: string, tokenCount: number, resolvedCount: number}} Rendered text plus token statistics.
 */
function renderTemplateText(template, tokens) {
  const result = { text: '', tokenCount: 0, resolvedCount: 0 };
  if (!template) return result;
  result.text = template.replace(TOKEN_PATTERN, (_, tokenName) => {
    result.tokenCount += 1;
    const resolved = Object.prototype.hasOwnProperty.call(tokens, tokenName) && typeof tokens[tokenName] === 'string'
      ? tokens[tokenName]
      : '';
    if (resolved.trim() !== '') result.resolvedCount += 1;
    return resolved;
  });
  return result;
}

/** Enables or disables template buttons from the current dirty/raw-error state (never while a request is running). */
function updateTemplatesControls() {
  const dirty = isTemplatesDirty();
  refreshDirtyBadge();
  // The save bar shows only while there is something to save or discard, an invalid Raw JSON edit included.
  els.templatesSaveBar.classList.toggle('hidden', !dirty && state.templates.rawError === null);
  if (state.busy) return;
  applyArtworkState();
  els.templatesSaveBtn.disabled = !dirty || state.templates.rawError !== null;
  // An invalid Raw JSON edit leaves the draft unchanged, so Discard must still be offered to escape it.
  els.templatesDiscardBtn.disabled = !dirty && state.templates.rawError === null;
  updateFieldControls();
}

/**
 * PUTs the full draft set; on success the server's echo becomes the new saved baseline.
 * @returns {Promise<void>} Resolves once the request has settled; failures are shown in the banner.
 */
async function saveTemplates() {
  if (state.busy || !state.templates.loaded) return;
  clearBanner();
  setBusy(true);
  try {
    const result = await apiFetch(TEMPLATES_PATH, {
      method: 'PUT',
      body: JSON.stringify(state.templates.draft)
    });
    state.templates.saved = normaliseTemplateSet(result && result.Templates);
    resetDraftFromSaved();
    showBanner('Important', null, ['Templates saved.']);
  } catch (err) {
    handleAuthOrError(err);
  } finally {
    setBusy(false);
  }
}

/**
 * Fetches the saved templates and sample tokens, then shows the editor.
 * @param {boolean} [preserveBanner=false] Keep the current banner (used after a reset action).
 * @returns {Promise<void>} Resolves once the request has settled; failures are shown in the banner.
 */
async function loadTemplates(preserveBanner = false) {
  if (!preserveBanner) clearBanner();
  setBusy(true);
  try {
    const data = await apiFetch(TEMPLATES_PATH);
    if (!data || typeof data !== 'object') throw new Error('The server returned an unexpected templates response.');
    const templates = state.templates;
    templates.saved = normaliseTemplateSet(data.Templates);
    templates.sampleTokens = data.SampleTokens && typeof data.SampleTokens === 'object' ? data.SampleTokens : {};
    templates.serverEventPreviews = data.ServerEventPreviews || {};
    els.previewSourceField.classList.toggle('hidden', Object.keys(templates.serverEventPreviews).length === 0);
    templates.loaded = true;
    renderActiveTab();
    resetDraftFromSaved();
  } catch (err) {
    handleAuthOrError(err);
  } finally {
    setBusy(false);
  }
}

function wireTemplateEvents() {
  els.previewSource.addEventListener('change', renderPreview);
  els.templateCardSelect.addEventListener('change', () => {
    if (refuseWhileRawInvalid()) {
      els.templateCardSelect.value = state.templates.activeCard;
      return;
    }
    state.templates.activeCard = els.templateCardSelect.value;
    refreshTemplateEditors();
  });

  els.templateModeVisualBtn.addEventListener('click', () => setEditorMode('visual'));
  els.templateModeRawBtn.addEventListener('click', () => setEditorMode('raw'));
  els.templateRawJson.addEventListener('input', applyRawJsonEdit);

  for (const input of [els.templateTitle, els.templateDescription, els.templateRawJson]) {
    trackLastFocusedInput(input);
  }
  wireVisualEditorInputs();
  els.templateAddFieldBtn.addEventListener('click', addField);
  els.templatesSaveBtn.addEventListener('click', saveTemplates);
  els.templatesDiscardBtn.addEventListener('click', () => {
    if (!state.templates.loaded) return;
    clearBanner();
    resetDraftFromSaved();
  });
}
