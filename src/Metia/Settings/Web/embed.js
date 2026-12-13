/*
 * Makes a plugin page look like part of the Shoko Web UI when it is shown inside it.
 *
 * The Web UI shows a plugin page (IPlugin.GetPages with CanEmbed) in a same-origin iframe. Nothing crosses into an
 * iframe on its own, so this copies three things from the Web UI onto the page:
 *   - the active theme's colour variables, which tokens.css reads (and follows the theme when it changes),
 *   - the theme's colour scheme, so a light theme gets light native controls,
 *   - the Web UI's font (Sora), with its @font-face rules.
 * The page scrolls inside its frame. Never grow the frame to the page's height: sticky and fixed elements (the save
 * bar, toasts) are placed against the frame, so in a frame as tall as the page they would sit out of view.
 * The Web UI can still make the frame a little taller than the space it shows (as tall as its settings menu), so
 * this also tells the page how much of the frame is hidden above and below, as --tjk-frame-hidden-top and
 * --tjk-frame-hidden-bottom, and brand.css keeps the save bar and toasts inside the part that shows.
 *
 * Opened on its own, the page keeps tokens.css's Shoko Gray fallbacks and the system font.
 * From tjk-plugins/design/page-kit/shoko/plugin-files/embed.js (kept local), with its classes renamed to Metia's
 * metia- prefix. Call tjkEmbedInShoko() once the page's markup exists.
 */
(() => {
    'use strict';

    // Every variable tokens.css reads. Add to both together.
    const THEME_VARS = [
        '--panel-background', '--panel-background-alt', '--panel-border', '--panel-text', '--panel-input',
        '--panel-text-primary', '--panel-text-important', '--panel-text-warning', '--panel-text-danger',
        '--button-primary', '--button-primary-border', '--button-primary-hover', '--button-primary-text',
        '--button-secondary', '--button-secondary-border', '--button-secondary-hover', '--button-secondary-text',
        '--button-danger', '--button-danger-border', '--button-danger-hover', '--button-danger-text'
    ];

    function parentDocument() {
        if (window.parent === window) return null;
        try {
            return window.parent.document;
        } catch (_) {
            return null; // Another origin: keep the Shoko Gray fallbacks.
        }
    }

    // Shoko puts the theme's class on <body> beside theme-shoko-gray, so a theme that leaves a variable out
    // still resolves to Shoko Gray's value there.
    function themeSource(parentDoc) {
        const body = parentDoc.body;
        if (body && /(^|\s)theme-/.test(body.className || '')) return body;
        return parentDoc.querySelector('[class*="theme-"]') || body || parentDoc.documentElement;
    }

    function applyTheme(parentDoc) {
        try {
            const styles = window.parent.getComputedStyle(themeSource(parentDoc));
            const root = document.documentElement.style;
            for (const name of THEME_VARS) {
                const value = styles.getPropertyValue(name).trim();
                // Clearing a variable the new theme lacks lets the Shoko Gray fallback show, not the old theme's colour.
                if (value) root.setProperty(name, value);
                else root.removeProperty(name);
            }
            const scheme = styles.getPropertyValue('color-scheme').trim();
            if (scheme && scheme !== 'normal') root.setProperty('color-scheme', scheme);
            const font = window.parent.getComputedStyle(parentDoc.body).getPropertyValue('font-family').trim();
            if (font) root.setProperty('font-family', font);
        } catch (_) {
            // A parent that cannot be read keeps the last applied, or fallback, theme.
        }
    }

    // The theme changes through the body's class (a different theme) or the theme stylesheet (an edited one).
    function watchTheme(parentDoc) {
        if (typeof MutationObserver !== 'function' || !parentDoc.body) return;
        const reapply = () => applyTheme(parentDoc);
        const observer = new MutationObserver(reapply);
        observer.observe(parentDoc.body, { attributes: true, attributeFilter: ['class'] });
        const themeLink = parentDoc.getElementById('theme-css');
        if (themeLink) {
            observer.observe(themeLink, { attributes: true, attributeFilter: ['href'] });
            themeLink.addEventListener('load', reapply);
        }
    }

    // Fonts do not cross into an iframe: copy the parent's @font-face rules for the families its body uses,
    // with their URLs made absolute against the stylesheet that declared them.
    function copyFonts(parentDoc) {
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
            style.id = 'metia-shoko-fonts';
            style.textContent = rules.join('\n');
            document.head.append(style);
        } catch (_) {
            // Without the parent's fonts the page keeps the system font stack.
        }
    }

    // The nearest parent element that scrolls the frame, or null when the parent window does.
    function scrollingAncestor(frame) {
        for (let node = frame.parentElement; node; node = node.parentElement) {
            if (/(auto|scroll)/.test(window.parent.getComputedStyle(node).overflowY)) return node;
        }
        return null;
    }

    // Measures how much of the frame the parent's scrolling hides above and below, and follows it as that changes.
    function trackVisibleArea(parentDoc) {
        const frame = window.frameElement;
        if (!frame || typeof frame.getBoundingClientRect !== 'function') return;
        const scroller = scrollingAncestor(frame);
        const root = document.documentElement.style;
        let pending = 0;
        const measure = () => {
            pending = 0;
            const box = frame.getBoundingClientRect();
            const clip = scroller ? scroller.getBoundingClientRect() : { top: 0, bottom: window.parent.innerHeight };
            const top = Math.max(0, clip.top, 0) - box.top;
            const bottom = box.bottom - Math.min(clip.bottom, window.parent.innerHeight);
            root.setProperty('--tjk-frame-hidden-top', `${Math.max(0, Math.round(top))}px`);
            root.setProperty('--tjk-frame-hidden-bottom', `${Math.max(0, Math.round(bottom))}px`);
        };
        const schedule = () => { if (!pending) pending = window.requestAnimationFrame(measure); };
        (scroller || parentDoc).addEventListener('scroll', schedule, { passive: true });
        window.parent.addEventListener('resize', schedule);
        window.addEventListener('resize', schedule);
        measure();
    }

    /**
     * Call once the page's markup exists.
     */
    window.tjkEmbedInShoko = () => {
        const parentDoc = parentDocument();
        if (!parentDoc) return;
        // Inside the Web UI the page background is transparent, so the Web UI's own background shows.
        document.documentElement.classList.add('metia-embedded');
        applyTheme(parentDoc);
        copyFonts(parentDoc);
        watchTheme(parentDoc);
        try {
            trackVisibleArea(parentDoc);
        } catch (_) {
            // Restricted parent access: the save bar and toasts keep their places in the frame.
        }
    };
})();
