/*
 * Media Query – Jellyfin web client integration.
 *
 * Injected into index.html by the plugin. It:
 *   1. adds "Find music" / "Find movies" / "Find series" next to the library header's Play All button
 *      (Modern layout: MUI toolbar; Legacy layout: icon button row),
 *   2. opens a full-screen search dialog built with the web client's own dialogHelper
 *      (history aware: Back / Esc / TV remote close it) and native markup (search field,
 *      cards, list rows, action sheet, toasts), so it follows the active theme,
 *   3. runs the configured actions on the ids returned by the external API.
 *
 * Talks only to /MediaQuery/* on the Jellyfin server; the external APIs, their URLs and
 * secrets never reach the browser.
 */
(function () {
    'use strict';

    if (window.__mediaQuery) {
        return;
    }
    window.__mediaQuery = { version: 1 };

    // ------------------------------------------------------------------ i18n

    var STRINGS = {
        en: {
            searchPlaceholder: 'Search',
            back: 'Back',
            more: 'More',
            retry: 'Retry',
            typeToSearch: 'Type at least {0} characters to search.',
            noResults: 'Sorry! No results found for "{0}"',
            searchFailed: 'Search failed',
            resultCount: '{0} results',
            resultCountOne: '1 result',
            actionDone: 'Done',
            actionFailed: 'Failed: {0}',
            actionPartial: '{0} of {1} succeeded',
            noActions: 'No actions are configured for this search.',
            confirmTitle: 'Confirm',
            confirmDefault: 'Run "{0}" on "{1}"?',
            unreachable: 'The server could not be reached.',
            backendUnreachable: 'The external service is unreachable.',
            backendTimeout: 'The external service did not answer in time.',
            forbidden: 'You are not allowed to use this.'
        },
        cs: {
            searchPlaceholder: 'Vyhledávání',
            back: 'Zpět',
            more: 'Více',
            retry: 'Zkusit znovu',
            typeToSearch: 'Pro vyhledávání zadejte alespoň {0} znaky.',
            noResults: 'Pro „{0}“ nebylo nic nalezeno',
            searchFailed: 'Vyhledávání selhalo',
            resultCount: 'Výsledků: {0}',
            resultCountOne: '1 výsledek',
            actionDone: 'Hotovo',
            actionFailed: 'Chyba: {0}',
            actionPartial: 'Úspěšně {0} z {1}',
            noActions: 'Pro toto vyhledávání nejsou nastavené žádné akce.',
            confirmTitle: 'Potvrzení',
            confirmDefault: 'Provést „{0}“ pro „{1}“?',
            unreachable: 'Server je nedostupný.',
            backendUnreachable: 'Externí služba je nedostupná.',
            backendTimeout: 'Externí služba neodpověděla včas.',
            forbidden: 'K této funkci nemáte oprávnění.'
        }
    };

    function lang() {
        var l = (document.documentElement.getAttribute('lang') || navigator.language || 'en').slice(0, 2).toLowerCase();
        return l;
    }

    function t(key) {
        var table = STRINGS[lang()] || STRINGS.en;
        var s = table[key] != null ? table[key] : (STRINGS.en[key] != null ? STRINGS.en[key] : key);
        for (var i = 1; i < arguments.length; i++) {
            s = s.split('{' + (i - 1) + '}').join(String(arguments[i]));
        }
        return s;
    }

    /** Picks the user's language from a server provided { lang: text, "": default } map. */
    function loc(map) {
        if (!map) {
            return '';
        }
        var l = lang();
        if (map[l] != null) return map[l];
        if (map[''] != null) return map[''];
        if (map.en != null) return map.en;
        for (var k in map) {
            if (Object.prototype.hasOwnProperty.call(map, k)) return map[k];
        }
        return '';
    }

    function esc(s) {
        return String(s == null ? '' : s)
            .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    /** Material icon names only; anything else falls back to a safe default. */
    function icon(name, fallback) {
        return /^[a-z0-9_]+$/.test(name || '') ? name : (fallback || 'bolt');
    }


    // ------------------------------------------------------------------ server API

    function client() {
        return window.ApiClient && window.ApiClient.accessToken && window.ApiClient.accessToken() ? window.ApiClient : null;
    }

    function request(method, path, body) {
        var c = client();
        if (!c) {
            return Promise.reject(new Error('not signed in'));
        }
        var opts = { type: method, url: c.getUrl(path), dataType: 'json' };
        if (body !== undefined) {
            opts.data = JSON.stringify(body);
            opts.contentType = 'application/json';
        }
        return c.ajax(opts);
    }

    /** Turns a rejected ajax call (fetch Response or Error) into a message. */
    function errorText(err) {
        var byStatus = { 502: 'backendUnreachable', 504: 'backendTimeout', 403: 'forbidden' };
        if (err && byStatus[err.status]) {
            return Promise.resolve(t(byStatus[err.status]));
        }
        if (err && typeof err.json === 'function') {
            return err.json().then(function (j) {
                return (j && (j.message || j.title)) || (err.status + ' ' + (err.statusText || ''));
            }, function () {
                return err.status + ' ' + (err.statusText || '');
            });
        }
        return Promise.resolve(err && err.message && err.message !== 'Failed to fetch' ? err.message : t('unreachable'));
    }

    var configCache = { token: null, promise: null };

    function getConfig() {
        var c = client();
        if (!c) {
            return Promise.resolve(null);
        }
        var token = c.accessToken();
        if (configCache.token !== token) {
            configCache.token = token;
            configCache.promise = request('GET', 'MediaQuery/ClientConfig').catch(function () {
                return null;
            });
        }
        return configCache.promise;
    }

    // ------------------------------------------------------------------ library header buttons

    var collectionTypeCache = {};

    function hashParams() {
        var h = location.hash || '';
        var q = h.indexOf('?');
        return new URLSearchParams(q >= 0 ? h.slice(q + 1) : '');
    }

    function currentCollectionType() {
        var p = hashParams();
        var ct = (p.get('collectionType') || '').toLowerCase();
        if (ct) {
            return Promise.resolve(ct);
        }
        var id = p.get('topParentId') || p.get('parentId');
        var c = client();
        if (!id || !c) {
            return Promise.resolve(null);
        }
        if (!collectionTypeCache[id]) {
            collectionTypeCache[id] = c.getItem(c.getCurrentUserId(), id).then(function (item) {
                return (item && item.CollectionType ? item.CollectionType : '').toLowerCase() || null;
            }, function () {
                return null;
            });
        }
        return collectionTypeCache[id];
    }

    function isVisible(el) {
        return !!el && !el.closest('.hide') && el.getClientRects().length > 0;
    }

    function labelFor(backend) {
        return loc(backend.buttonLabel) || backend.key;
    }

    /** Modern layout: a sibling of the Play All button group, styled by cloning Play All's own classes. */
    function buildModernButton(playBtn, backend) {
        var label = labelFor(backend);
        var b = document.createElement('button');
        b.type = 'button';
        b.className = Array.prototype.filter.call(playBtn.classList, function (c) {
            return c.indexOf('MuiButtonGroup') !== 0 && c !== 'Mui-disabled' && c !== 'Mui-focusVisible';
        }).join(' ') + ' mqLibraryButton mqLibraryButton-modern';
        b.title = label;
        b.setAttribute('aria-label', label);
        var start = playBtn.querySelector('.MuiButton-startIcon');
        var hasText = Array.prototype.some.call(playBtn.childNodes, function (n) {
            return n.nodeType === 3 && n.textContent.trim();
        });
        var iconHtml = '<span class="material-icons mqButtonIcon ' + icon(backend.icon, 'search') + '" aria-hidden="true"></span>';
        if (hasText && start) {
            b.innerHTML = '<span class="' + esc(start.className) + '">' + iconHtml + '</span>' + esc(label);
        } else {
            b.innerHTML = iconHtml;
        }
        return b;
    }

    /** Legacy layout: an icon button like Play All / Shuffle next to it. */
    function buildLegacyButton(backend) {
        var label = labelFor(backend);
        var b = document.createElement('button');
        b.type = 'button';
        b.setAttribute('is', 'paper-icon-button-light');
        b.className = 'paper-icon-button-light autoSize mqLibraryButton mqLibraryButton-legacy';
        b.title = label;
        b.setAttribute('aria-label', label);
        b.innerHTML = '<span class="material-icons ' + icon(backend.icon, 'search') + '" aria-hidden="true"></span>';
        return b;
    }

    function anchors() {
        var list = [];
        // Modern layout (MUI): the contained ButtonGroup in the library toolbar holding Play All.
        document.querySelectorAll('.MuiToolbar-root .MuiButtonGroup-contained [data-testid="PlayArrowIcon"]').forEach(function (svg) {
            var btn = svg.closest('button');
            var group = btn && btn.closest('.MuiButtonGroup-root');
            if (group && isVisible(group)) {
                list.push({ kind: 'modern', after: group, play: btn });
            }
        });
        // Legacy layout: icon buttons in the visible tab.
        document.querySelectorAll('.btnPlayAll').forEach(function (btn) {
            if (!isVisible(btn)) return;
            var shuffle = btn.parentNode.querySelector('.btnShuffle');
            list.push({ kind: 'legacy', after: shuffle && !shuffle.classList.contains('hide') ? shuffle : btn, play: btn });
        });
        return list;
    }

    function removeButtons(except) {
        document.querySelectorAll('.mqLibraryButton').forEach(function (b) {
            if (!except || except.indexOf(b) < 0) b.remove();
        });
    }

    var syncing = false;
    var syncAgain = false;

    function syncButtons() {
        if (syncing) {
            syncAgain = true;
            return;
        }
        syncing = true;
        syncAgain = false;

        var list = anchors();
        if (!list.length) {
            removeButtons();
            syncing = false;
            return;
        }

        Promise.all([getConfig(), currentCollectionType()]).then(function (r) {
            var cfg = r[0];
            var ct = r[1];
            var keep = [];
            if (cfg && cfg.enabled && cfg.libraryButtons && ct) {
                var backends = cfg.backends.filter(function (b) {
                    return b.libraryTypes.indexOf(ct) >= 0;
                });
                list.forEach(function (a) {
                    var prev = a.after;
                    backends.forEach(function (backend) {
                        var signature = backend.key + '|' + lang() + '|' + (a.kind === 'modern' ? a.play.className + a.play.childNodes.length : '');
                        var existing = prev.nextElementSibling;
                        if (!existing || !existing.classList.contains('mqLibraryButton') || existing.getAttribute('data-mq-sig') !== signature) {
                            var b = a.kind === 'modern' ? buildModernButton(a.play, backend) : buildLegacyButton(backend);
                            b.setAttribute('data-mq-sig', signature);
                            b.addEventListener('click', function (e) {
                                e.preventDefault();
                                e.stopPropagation();
                                openSearch(backend);
                            });
                            prev.insertAdjacentElement('afterend', b);
                            existing = b;
                        }
                        keep.push(existing);
                        prev = existing;
                    });
                });
            }
            removeButtons(keep);
        }).catch(function (e) {
            console.warn('[MediaQuery] cannot add library buttons', e);
        }).then(function () {
            syncing = false;
            if (syncAgain) scheduleSync();
        });
    }

    var scheduled = false;

    function scheduleSync() {
        if (scheduled) return;
        scheduled = true;
        requestAnimationFrame(function () {
            scheduled = false;
            syncButtons();
        });
    }

    // ------------------------------------------------------------------ search dialog

    function dialogs() {
        return window.Dashboard && window.Dashboard.dialogHelper;
    }

    function toast(text) {
        if (window.Dashboard && window.Dashboard.alert) {
            window.Dashboard.alert(String(text));
        }
    }

    function confirmDialog(text, title) {
        return new Promise(function (resolve) {
            if (window.Dashboard && window.Dashboard.confirm) {
                window.Dashboard.confirm(text, title, resolve);
            } else {
                resolve(window.confirm(text));
            }
        });
    }

    /** In the TV layout the web client already maps Esc / remote Back to closing dialogs. */
    function closeOnEscape(dlg, dh, shouldSkip) {
        dlg.addEventListener('keydown', function (e) {
            if (e.key !== 'Escape' || e.defaultPrevented || document.documentElement.classList.contains('layout-tv')) return;
            if (shouldSkip && shouldSkip(e)) return;
            e.preventDefault();
            e.stopPropagation();
            dh.close(dlg);
        });
    }

    function storageKey(backend) {
        return 'mediaquery-last-' + backend.key;
    }

    function openSearch(backend) {
        var dh = dialogs();
        if (!dh) {
            console.error('[MediaQuery] Dashboard.dialogHelper is not available in this web client.');
            return;
        }

        // Tabs (e.g. Tracks / Albums): each tab is the backend with its own search settings and actions.
        var base = backend;
        var tabs = base.tabs || [];
        var tabKey = null;
        try {
            tabKey = sessionStorage.getItem('mediaquery-tab-' + base.key);
        } catch (e) { /* ignore */ }
        function selectTab(key) {
            var tab = tabs.filter(function (x) { return x.tab === key; })[0] || tabs[0];
            backend = tab ? Object.assign({}, base, tab) : base;
            tabKey = tab ? tab.tab : null;
        }
        selectTab(tabKey);

        var dlg = dh.createDialog({ size: 'fullscreen', removeOnClose: true, scrollY: false, lockScroll: true });
        dlg.classList.add('formDialog', 'mqDialog', 'mqDialog-' + backend.key);
        var title = loc(backend.title) || labelFor(backend);

        dlg.innerHTML =
            '<div class="formDialogHeader">' +
            '  <button type="button" is="paper-icon-button-light" class="btnCancel autoSize paper-icon-button-light" tabindex="-1" title="' + esc(t('back')) + '">' +
            '    <span class="material-icons arrow_back" aria-hidden="true"></span></button>' +
            '  <h3 class="formDialogHeaderTitle">' + esc(title) + '</h3>' +
            '</div>' +
            '<div class="formDialogContent smoothScrollY mqContent">' +
            '  <form class="padded-left padded-right searchFields mqSearchFields" autocomplete="off">' +
            '    <div class="searchFieldsInner mqSearchFieldsInner">' +
            '      <span class="searchfields-icon material-icons search mqSearchIcon" aria-hidden="true"></span>' +
            '      <div class="inputContainer flex-grow mqInputContainer">' +
            '        <input id="mqSearchInput-' + backend.key + '" type="search" class="emby-input searchfields-txtSearch mqSearchInput"' +
            '          data-keyboard="true" autocomplete="off" spellcheck="false" enterkeyhint="search"' +
            '          placeholder="' + esc(t('searchPlaceholder')) + '" aria-label="' + esc(title) + '">' +
            '        <div class="mqProgress" aria-hidden="true"><div class="mqProgressBar"></div></div>' +
            '      </div>' +
            '    </div>' +
            (tabs.length ? '    <div class="mqTabs" role="tablist">' + tabs.map(function (x) {
                return '<button type="button" is="emby-button" role="tab" class="emby-tab-button emby-button mqTab" data-tab="' + esc(x.tab) + '">' +
                    '<div class="emby-button-foreground">' + esc(loc(x.tabLabel) || x.tab) + '</div></button>';
            }).join('') + '</div>' : '') +
            '  </form>' +
            '  <div class="mqStatus padded-left padded-right" role="status" aria-live="polite"></div>' +
            '  <div class="mqResults padded-left padded-right padded-bottom-page"></div>' +
            '</div>';

        var input = dlg.querySelector('.mqSearchInput');
        var form = dlg.querySelector('form');
        var status = dlg.querySelector('.mqStatus');
        var resultsEl = dlg.querySelector('.mqResults');
        var progress = dlg.querySelector('.mqProgress');

        var state = { seq: 0, query: '', items: [], timer: null, closed: false, lastAt: 0 };

        function markTab() {
            dlg.querySelectorAll('.mqTab').forEach(function (b) {
                var on = b.getAttribute('data-tab') === tabKey;
                b.classList.toggle('emby-tab-button-active', on);
                b.setAttribute('aria-selected', on ? 'true' : 'false');
            });
        }
        markTab();

        dlg.querySelectorAll('.mqTab').forEach(function (b) {
            b.addEventListener('click', function () {
                var key = b.getAttribute('data-tab');
                if (key === tabKey) return;
                selectTab(key);
                try {
                    sessionStorage.setItem('mediaquery-tab-' + base.key, key);
                } catch (e) { /* ignore */ }
                markTab();
                state.items = [];
                resultsEl.innerHTML = '';
                schedule(true, 0);
            });
        });

        /**
         * Runs a search after `wait` ms, but never sooner than SEARCH_DELAY_MS after the previous request,
         * so the backend gets at most one search per delay.
         */
        function schedule(force, wait) {
            clearTimeout(state.timer);
            var gap = backend.searchDelayMs - (Date.now() - state.lastAt);
            state.timer = setTimeout(function () {
                runSearch(input.value, force);
            }, Math.max(wait, gap, 0));
        }

        dlg.querySelector('.btnCancel').addEventListener('click', function () {
            dh.close(dlg);
        });
        // First Esc clears the field (browser behaviour of type=search), the next one closes.
        closeOnEscape(dlg, dh, function (e) {
            return e.target === input && input.value;
        });

        function setBusy(on) {
            progress.classList.toggle('mqProgress-active', !!on);
        }

        function showStatus(html) {
            status.innerHTML = html || '';
            status.classList.toggle('hide', !html);
        }

        function showHint() {
            resultsEl.innerHTML = '';
            showStatus('<div class="noItemsMessage centerMessage mqHint">' + esc(t('typeToSearch', backend.minQueryLength)) + '</div>');
        }

        function runSearch(query, force) {
            query = (query || '').trim();
            if (!force && query === state.query && state.items.length) {
                return;
            }
            state.query = query;
            try {
                sessionStorage.setItem(storageKey(backend), query);
            } catch (e) { /* private mode */ }

            if (query.length < backend.minQueryLength) {
                state.seq++;
                state.items = [];
                setBusy(false);
                showHint();
                return;
            }

            var seq = ++state.seq;
            state.lastAt = Date.now();
            setBusy(true);
            request('GET', 'MediaQuery/' + encodeURIComponent(backend.key) + '/Search?query=' + encodeURIComponent(query) + '&lang=' + encodeURIComponent(lang()) +
                (tabKey ? '&tab=' + encodeURIComponent(tabKey) : ''))
                .then(function (res) {
                    if (seq !== state.seq || state.closed) return;
                    setBusy(false);
                    state.items = (res && res.items) || [];
                    render();
                }, function (err) {
                    if (seq !== state.seq || state.closed) return;
                    setBusy(false);
                    state.items = [];
                    resultsEl.innerHTML = '';
                    errorText(err).then(function (msg) {
                        if (seq !== state.seq) return;
                        showStatus(
                            '<div class="noItemsMessage centerMessage mqError">' +
                            '<span class="material-icons error_outline mqErrorIcon" aria-hidden="true"></span>' +
                            '<div><b>' + esc(t('searchFailed')) + '</b></div><div class="secondary">' + esc(msg) + '</div>' +
                            '<button type="button" is="emby-button" class="emby-button raised button-submit mqRetry">' + esc(t('retry')) + '</button></div>');
                        status.querySelector('.mqRetry').addEventListener('click', function () {
                            runSearch(input.value, true);
                        });
                    });
                });
        }

        function render() {
            var items = state.items;
            if (!items.length) {
                resultsEl.innerHTML = '';
                showStatus('<div class="noItemsMessage centerMessage">' + esc(t('noResults', state.query)) + '</div>');
                return;
            }
            showStatus('');
            var count = items.length === 1 ? t('resultCountOne') : t('resultCount', items.length);
            var html = '<h2 class="sectionTitle mqCount' + (backend.layout === 'list' ? ' mqCount-list' : '') + '">' + esc(count) + '</h2>';
            html += backend.layout === 'list' ? renderList(items) : renderCards(items);
            resultsEl.innerHTML = html;
        }

        /** The primary action: the configured default, or the only action when there is just one. */
        function defaultAction() {
            if (backend.actions.length === 1) return backend.actions[0];
            for (var i = 0; i < backend.actions.length; i++) {
                if (backend.actions[i].key === backend.defaultAction) return backend.actions[i];
            }
            return null;
        }

        function imageStyle(item) {
            if (!item.image) return '';
            var url = /^https?:\/\//i.test(item.image) ? item.image : client().getUrl(item.image);
            return ' style="background-image:url(&quot;' + esc(url.replace(/"/g, '%22')) + '&quot;)"';
        }

        function fallbackIcon() {
            return { music: 'audiotrack', series: 'tv' }[backend.key] || 'movie';
        }

        function renderCards(items) {
            var shape = backend.cardShape;
            var da = defaultAction();
            var html = '<div class="itemsContainer vertical-wrap mqCards">';
            items.forEach(function (item, index) {
                var label = esc(item.title);
                html += '<div class="card ' + shape + 'Card card-hoverable mqItem" data-index="' + index + '">' +
                    '<div class="cardBox cardBox-bottompadded">' +
                    '<div class="cardScalable">' +
                    '<div class="cardPadder cardPadder-' + shape + '"></div>' +
                    '<button type="button" class="cardImageContainer cardContent coveredImage itemAction mqOpen' + (item.image ? '' : ' defaultCardBackground defaultCardBackground' + ((index % 5) + 1)) + '"' +
                    imageStyle(item) + ' aria-label="' + label + '" data-mq="open">' +
                    (item.image ? '' : '<span class="cardImageIcon material-icons ' + fallbackIcon() + '" aria-hidden="true"></span>') +
                    '</button>' +
                    '<div class="mqIndicator" aria-hidden="true"></div>' +
                    '<div class="cardOverlayContainer mqOverlay" data-mq="open">' +
                    (da ? '<button type="button" is="paper-icon-button-light" class="cardOverlayButton cardOverlayButton-hover itemAction paper-icon-button-light cardOverlayFab-primary" data-mq="default" title="' + esc(loc(da.label)) + '">' +
                        '<span class="material-icons cardOverlayButtonIcon cardOverlayButtonIcon-hover ' + icon(da.icon) + '" aria-hidden="true"></span></button>' : '') +
                    '<div class="cardOverlayButton-br flex">' +
                    '<button type="button" is="paper-icon-button-light" class="cardOverlayButton cardOverlayButton-hover itemAction paper-icon-button-light" data-mq="menu" title="' + esc(t('more')) + '">' +
                    '<span class="material-icons cardOverlayButtonIcon cardOverlayButtonIcon-hover more_vert" aria-hidden="true"></span></button>' +
                    '</div></div>' +
                    '</div>' +
                    '<div class="cardText cardTextCentered cardText-first"><bdi>' + label + '</bdi></div>' +
                    (item.subtitle ? '<div class="cardText cardTextCentered cardText-secondary"><bdi>' + esc(item.subtitle) + '</bdi></div>' : '') +
                    '</div></div>';
            });
            return html + '</div>';
        }

        function renderList(items) {
            var da = defaultAction();
            var html = '<div class="itemsContainer vertical-list paperList mqList">';
            items.forEach(function (item, index) {
                html += '<div class="listItem listItem-border mqItem" data-index="' + index + '">' +
                    '<button type="button" class="listItemImage cardImageContainer coveredImage itemAction mqListImage' + (item.image ? '' : ' defaultCardBackground defaultCardBackground' + ((index % 5) + 1)) + '"' +
                    imageStyle(item) + ' data-mq="open" aria-label="' + esc(item.title) + '">' +
                    (item.image ? '' : '<span class="material-icons ' + fallbackIcon() + '" aria-hidden="true"></span>') +
                    '<div class="mqIndicator" aria-hidden="true"></div>' +
                    '</button>' +
                    '<div class="listItemBody itemAction mqListBody" data-mq="open">' +
                    '<div class="listItemBodyText"><bdi>' + esc(item.title) + '</bdi></div>' +
                    (item.subtitle ? '<div class="listItemBodyText secondary"><bdi>' + esc(item.subtitle) + '</bdi></div>' : '') +
                    (item.overview ? '<div class="listItemBodyText secondary listItem-overview mqOverview">' + esc(item.overview) + '</div>' : '') +
                    '</div>' +
                    (item.aside ? '<div class="secondary listItemMediaInfo"><div class="mediaInfoItem">' + esc(item.aside) + '</div></div>' : '') +
                    (da ? '<button type="button" is="paper-icon-button-light" class="listItemButton paper-icon-button-light" data-mq="default" title="' + esc(loc(da.label)) + '">' +
                        '<span class="material-icons ' + icon(da.icon) + '" aria-hidden="true"></span></button>' : '') +
                    '<button type="button" is="paper-icon-button-light" class="listItemButton paper-icon-button-light" data-mq="menu" title="' + esc(t('more')) + '">' +
                    '<span class="material-icons more_vert" aria-hidden="true"></span></button>' +
                    '</div>';
            });
            return html + '</div>';
        }

        // --- actions

        function runAction(action, item, itemEl) {
            var text = (item.confirm && item.confirm[action.key]) || t('confirmDefault', loc(action.label), item.title);
            var go = action.confirm
                ? confirmDialog(text, loc(action.label) || t('confirmTitle'))
                : Promise.resolve(true);

            return go.then(function (ok) {
                if (!ok) return;
                if (itemEl) itemEl.classList.add('mqItem-busy');
                return request('POST', 'MediaQuery/' + encodeURIComponent(backend.key) + '/Actions/' + encodeURIComponent(action.key), { ids: [item.id], lang: lang(), tab: tabKey })
                    .then(function (res) {
                        var r = res && res.results && res.results[0];
                        if (r && r.success) {
                            toast(r.message || (loc(action.label) + ': ' + t('actionDone')));
                            if (itemEl) {
                                itemEl.classList.remove('mqItem-failed');
                                itemEl.classList.add('mqItem-done');
                                var ind = itemEl.querySelector('.mqIndicator');
                                if (ind) ind.innerHTML = '<span class="material-icons ' + icon(action.icon) + '"></span>';
                            }
                        } else {
                            var known = r && { 502: 'backendUnreachable', 504: 'backendTimeout' }[r.status];
                            toast(t('actionFailed', known ? t(known) : (r && r.message) || '?'));
                            if (itemEl) itemEl.classList.add('mqItem-failed');
                        }
                    }, function (err) {
                        return errorText(err).then(function (msg) {
                            toast(t('actionFailed', msg));
                            if (itemEl) itemEl.classList.add('mqItem-failed');
                        });
                    })
                    .then(function () {
                        if (itemEl) itemEl.classList.remove('mqItem-busy');
                    });
            });
        }

        function showActionSheet(item, itemEl, anchor) {
            var actions = backend.actions;
            if (!actions.length) {
                toast(t('noActions'));
                return;
            }

            var positioned = anchor && window.matchMedia('(min-width: 50em) and (pointer: fine)').matches;
            var sheet = dh.createDialog({
                removeOnClose: true,
                entryAnimationDuration: 160,
                exitAnimationDuration: 100,
                autoFocus: true,
                scrollY: false
            });
            sheet.classList.add('actionSheet', 'actionsheet-not-fullscreen', 'mqActionSheet');

            var html = '<div class="actionSheetContent' + (positioned ? '' : ' actionSheetContent-centered') + '">';
            if (!positioned) {
                html += '<h1 class="actionSheetTitle">' + esc(item.title) + '</h1>';
                if (item.subtitle) html += '<p class="actionSheetText">' + esc(item.subtitle) + '</p>';
            }
            html += '<div class="actionSheetScroller scrollY">';
            actions.forEach(function (a, i) {
                html += '<button type="button" is="emby-button" class="listItem listItem-button actionSheetMenuItem emby-button" data-index="' + i + '"' + (i === 0 ? ' autofocus' : '') + '>' +
                    '<span class="actionsheetMenuItemIcon listItemIcon listItemIcon-transparent material-icons ' + icon(a.icon) + '" aria-hidden="true"></span>' +
                    '<div class="listItemBody actionsheetListItemBody"><div class="listItemBodyText actionSheetItemText">' + esc(loc(a.label)) + '</div></div>' +
                    '</button>';
            });
            html += '</div></div>';
            sheet.innerHTML = html;

            var chosen = null;
            closeOnEscape(sheet, dh);
            sheet.addEventListener('click', function (e) {
                var btn = e.target.closest('.actionSheetMenuItem');
                if (btn) {
                    chosen = actions[+btn.getAttribute('data-index')];
                    dh.close(sheet);
                }
            });

            if (positioned) {
                sheet.style.position = 'fixed';
                sheet.style.margin = '0';
                sheet.style.visibility = 'hidden';
            }

            dh.open(sheet).then(function () {
                if (chosen) runAction(chosen, item, itemEl);
            });

            if (positioned) {
                // Same placement rule as the native action sheet: next to the button, kept on screen.
                requestAnimationFrame(function () {
                    var r = anchor.getBoundingClientRect();
                    var w = sheet.offsetWidth;
                    var h = sheet.offsetHeight;
                    var left = Math.min(Math.max(8, r.left + r.width / 2 - w / 2), window.innerWidth - w - 8);
                    var top = r.bottom + 4;
                    if (top + h > window.innerHeight - 8) top = Math.max(8, r.top - h - 4);
                    sheet.style.left = left + 'px';
                    sheet.style.top = top + 'px';
                    sheet.style.visibility = '';
                });
            }
        }

        resultsEl.addEventListener('click', function (e) {
            var target = e.target.closest('[data-mq]');
            var itemEl = e.target.closest('.mqItem');
            if (!target || !itemEl) return;
            var item = state.items[+itemEl.getAttribute('data-index')];
            if (!item) return;
            e.preventDefault();
            e.stopPropagation();
            var kind = target.getAttribute('data-mq');
            if (itemEl.classList.contains('mqItem-busy')) return;

            if (kind === 'default' && defaultAction()) {
                runAction(defaultAction(), item, itemEl);
            } else if (kind === 'menu') {
                showActionSheet(item, itemEl, target);
            } else {
                // Clicking / tapping the item itself opens its action sheet (title + actions), so a stray
                // tap while scrolling never fires an action; the explicit primary button runs it directly.
                showActionSheet(item, itemEl, null);
            }
        });

        // Long-press / right click opens the menu, like native cards.
        resultsEl.addEventListener('contextmenu', function (e) {
            var itemEl = e.target.closest('.mqItem');
            if (!itemEl) return;
            var item = state.items[+itemEl.getAttribute('data-index')];
            if (!item) return;
            e.preventDefault();
            showActionSheet(item, itemEl, null);
        });

        // --- search input

        form.addEventListener('submit', function (e) {
            e.preventDefault();
            schedule(true, 0);
            input.blur && window.matchMedia('(pointer: coarse)').matches && input.blur();
        });

        input.addEventListener('input', function () {
            clearTimeout(state.timer);
            if (backend.liveSearch) {
                schedule(false, backend.searchDelayMs);
            } else if (input.value.trim().length < backend.minQueryLength) {
                showHint();
            }
        });

        dlg.addEventListener('close', function () {
            state.closed = true;
            clearTimeout(state.timer);
        });

        var last = '';
        try {
            last = sessionStorage.getItem(storageKey(backend)) || '';
        } catch (e) { /* ignore */ }

        dh.open(dlg);
        input.value = last;
        if (last.trim().length >= backend.minQueryLength) {
            runSearch(last, true);
        } else {
            showHint();
        }
        setTimeout(function () {
            input.focus();
            if (input.select) input.select();
        }, 50);
    }

    // ------------------------------------------------------------------ bootstrap

    function start() {
        var observer = new MutationObserver(scheduleSync);
        observer.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['class'] });
        new MutationObserver(scheduleSync).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
        window.addEventListener('hashchange', scheduleSync);
        document.addEventListener('viewshow', scheduleSync);
        scheduleSync();
        window.__mediaQuery.open = function (key) {
            return getConfig().then(function (cfg) {
                var b = cfg && cfg.backends.filter(function (x) { return x.key === key; })[0];
                if (b) openSearch(b);
                return !!b;
            });
        };
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', start);
    } else {
        start();
    }
})();
