/*
 * Ani-Sync - AniList panel for the Jellyfin web client.
 * Adds an AniList button/strip to item detail pages (series, seasons, episodes, movies) that lets the
 * logged-in user rate the anime, change status/progress/rewatches/notes, and (admins) fix the linked anime.
 * Also shows a "rate this anime" pop-up when Ani-Sync marks an anime as completed on AniList.
 */
(function () {
    'use strict';
    if (window.__aniSyncAniList) return;
    window.__aniSyncAniList = true;

    // ---------------------------------------------------------------- i18n
    const PT = (navigator.language || '').toLowerCase().startsWith('pt');
    const T = PT ? {
        status: 'Status', score: 'Nota', progress: 'Progresso', rewatches: 'Reassistido', notes: 'Notas',
        private: 'Privado', save: 'Salvar', saved: 'Salvo no AniList!', remove: 'Remover da lista', close: 'Fechar',
        removeConfirm: 'Remover este anime da sua lista do AniList?', removed: 'Removido da lista',
        addPlanning: 'Adicionar a Planejado', notOnList: 'Fora da sua lista', average: 'Média',
        episodes: 'eps', linkedTo: 'Anime vinculado', change: 'Alterar', resetLink: 'Voltar ao automático',
        search: 'Buscar no AniList...', notLinked: 'Não foi possível identificar este anime no AniList.',
        askAdmin: 'Peça a um administrador para vincular manualmente.', error: 'Erro', unreachable: 'Não foi possível falar com o AniList (o token pode ter expirado - reautentique no Ani-Sync).',
        finished: 'Você terminou', rateIt: 'Que nota você dá?', skip: 'Agora não', promptToggle: 'Perguntar a nota quando eu terminar um anime',
        source: { manual: 'manual', metadata: 'metadados', anidb: 'AniDB', search: 'busca por título' },
        linkSaved: 'Vínculo salvo', noResults: 'Nenhum resultado', open: 'Abrir no AniList', nextEp: 'Próximo ep.',
        statuses: { CURRENT: 'Assistindo', PLANNING: 'Planejado', COMPLETED: 'Completo', REPEATING: 'Reassistindo', PAUSED: 'Pausado', DROPPED: 'Dropado' }
    } : {
        status: 'Status', score: 'Score', progress: 'Progress', rewatches: 'Rewatches', notes: 'Notes',
        private: 'Private', save: 'Save', saved: 'Saved to AniList!', remove: 'Remove from list', close: 'Close',
        removeConfirm: 'Remove this anime from your AniList list?', removed: 'Removed from list',
        addPlanning: 'Add to Planning', notOnList: 'Not on your list', average: 'Average',
        episodes: 'eps', linkedTo: 'Linked anime', change: 'Change', resetLink: 'Back to automatic',
        search: 'Search AniList...', notLinked: 'Could not identify this anime on AniList.',
        askAdmin: 'Ask an administrator to link it manually.', error: 'Error', unreachable: 'Could not reach AniList (the token may have expired - re-authenticate in Ani-Sync).',
        finished: 'You finished', rateIt: 'How would you rate it?', skip: 'Not now', promptToggle: 'Ask me for a score when I finish an anime',
        source: { manual: 'manual', metadata: 'metadata', anidb: 'AniDB', search: 'title search' },
        linkSaved: 'Link saved', noResults: 'No results', open: 'Open on AniList', nextEp: 'Next ep.',
        statuses: { CURRENT: 'Watching', PLANNING: 'Planning', COMPLETED: 'Completed', REPEATING: 'Rewatching', PAUSED: 'Paused', DROPPED: 'Dropped' }
    };
    const STATUSES = ['CURRENT', 'PLANNING', 'COMPLETED', 'REPEATING', 'PAUSED', 'DROPPED'];
    const PROMPT_KEY = 'anisync-anilist-prompt-enabled';

    const ANILIST_ICON = '<svg viewBox="0 0 24 24" width="1em" height="1em" aria-hidden="true"><path fill="currentColor" d="M6.36 2.85h4.35l6.07 18.3h-4.36l-1.15-3.62H6.58l-1.12 3.62H1.13zm1.27 11.1h3.05L9.15 9.04zm8.71-11.1h3.37c.9 0 1.36.45 1.36 1.35v12.98h2.8v2.62c0 .9-.45 1.35-1.36 1.35h-1.24z"/></svg>';

    // ---------------------------------------------------------------- utils
    function esc(value) {
        return String(value == null ? '' : value).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    }

    function client() { return window.ApiClient; }

    async function request(method, path, body) {
        const api = client();
        const response = await fetch(api.getUrl(path), {
            method,
            headers: {
                'Authorization': 'MediaBrowser Token="' + api.accessToken() + '"',
                'Content-Type': 'application/json'
            },
            body: body !== undefined ? JSON.stringify(body) : undefined
        });
        const text = await response.text();
        if (!response.ok) throw new Error(text || ('HTTP ' + response.status));
        return text ? JSON.parse(text) : null;
    }

    function toast(message) {
        const el = document.createElement('div');
        el.className = 'anisync-toast';
        el.textContent = message;
        document.body.appendChild(el);
        setTimeout(() => el.classList.add('show'), 10);
        setTimeout(() => { el.classList.remove('show'); setTimeout(() => el.remove(), 300); }, 2600);
    }

    function today() {
        const d = new Date();
        return { year: d.getFullYear(), month: d.getMonth() + 1, day: d.getDate() };
    }

    function hasDate(date) { return !!(date && date.year); }

    function scoreLabel(score, format) {
        if (!score) return '-';
        switch (format) {
            case 'POINT_100': return score + '/100';
            case 'POINT_10_DECIMAL': return Number(score).toFixed(1) + '/10';
            case 'POINT_5': return '★'.repeat(Math.round(score)) + '☆'.repeat(5 - Math.round(score));
            case 'POINT_3': return ['', '🙁', '😐', '🙂'][Math.round(score)] || score;
            default: return score + '/10';
        }
    }

    // ---------------------------------------------------------------- styles
    function injectStyles() {
        if (document.getElementById('anisync-styles')) return;
        const style = document.createElement('style');
        style.id = 'anisync-styles';
        style.textContent = `
.anisync-strip{display:flex;flex-wrap:wrap;align-items:center;gap:.5em;margin:.6em 0 .2em;font-size:.95em;cursor:pointer;user-select:none}
.anisync-strip .anisync-chip{display:inline-flex;align-items:center;gap:.35em;padding:.25em .7em;border-radius:1em;background:rgba(255,255,255,.1);white-space:nowrap}
.anisync-strip .anisync-chip.brand{background:#02a9ff;color:#fff;font-weight:600}
.anisync-strip:hover .anisync-chip{background:rgba(255,255,255,.18)}.anisync-strip:hover .anisync-chip.brand{background:#3db4f2}
.anisync-overlay{position:fixed;inset:0;z-index:99999;background:rgba(0,0,0,.65);display:flex;align-items:center;justify-content:center;padding:1em}
.anisync-dialog{background:#1c1f26;color:#eee;border-radius:.8em;width:min(560px,100%);max-height:92vh;overflow:auto;box-shadow:0 10px 40px rgba(0,0,0,.6);font-size:15px}
.anisync-banner{height:110px;background:#2b2d42 center/cover no-repeat;border-radius:.8em .8em 0 0;position:relative}
.anisync-head{display:flex;gap:1em;padding:0 1.2em;margin-top:-55px;position:relative}
.anisync-head img{width:95px;height:135px;object-fit:cover;border-radius:.4em;box-shadow:0 4px 14px rgba(0,0,0,.5);flex-shrink:0;background:#333}
.anisync-head .anisync-title{align-self:flex-end;padding-bottom:.3em;min-width:0}
.anisync-head h2{margin:0 0 .25em;font-size:1.2em;line-height:1.25}
.anisync-head a{color:#3db4f2;text-decoration:none}
.anisync-meta{opacity:.75;font-size:.85em}
.anisync-body{padding:1em 1.2em 1.2em}
.anisync-prompt{background:rgba(2,169,255,.15);border-left:3px solid #02a9ff;padding:.6em .8em;border-radius:.3em;margin-bottom:1em}
.anisync-row{display:grid;grid-template-columns:repeat(auto-fit,minmax(140px,1fr));gap:.8em;margin-bottom:.9em}
.anisync-field label{display:block;font-size:.8em;opacity:.7;margin-bottom:.3em}
.anisync-field select,.anisync-field input[type=number],.anisync-field textarea,.anisync-search input{width:100%;box-sizing:border-box;background:#11131a;color:#eee;border:1px solid #3a3f4b;border-radius:.35em;padding:.5em;font:inherit}
.anisync-field textarea{min-height:4.5em;resize:vertical}
.anisync-progress{display:flex;gap:.4em;align-items:center}
.anisync-progress input{flex:1}
.anisync-btn{background:#3a3f4b;color:#fff;border:0;border-radius:.35em;padding:.55em 1em;font:inherit;cursor:pointer}
.anisync-btn:hover{filter:brightness(1.2)}.anisync-btn:disabled{opacity:.5;cursor:default}
.anisync-btn.primary{background:#02a9ff}.anisync-btn.danger{background:#b3261e}.anisync-btn.small{padding:.35em .7em;font-size:.85em}
.anisync-actions{display:flex;flex-wrap:wrap;gap:.5em;justify-content:flex-end;margin-top:1em}
.anisync-actions .spacer{flex:1}
.anisync-stars{display:flex;gap:.15em;font-size:1.7em;line-height:1}
.anisync-stars span{cursor:pointer;color:#555;transition:color .1s}.anisync-stars span.on{color:#f5c518}
.anisync-stars.faces span{filter:grayscale(1);opacity:.5}.anisync-stars.faces span.on{filter:none;opacity:1}
.anisync-slider{display:flex;gap:.6em;align-items:center}.anisync-slider input[type=range]{flex:1}.anisync-slider input[type=number]{width:5.5em}
.anisync-clear{background:none;border:0;color:#aaa;cursor:pointer;font-size:.8em;margin-left:.5em}
.anisync-link{margin-top:1.2em;padding-top:.9em;border-top:1px solid #333;font-size:.88em}
.anisync-search{margin-top:.6em}
.anisync-results{max-height:260px;overflow:auto;margin-top:.5em}
.anisync-result{display:flex;gap:.6em;align-items:center;padding:.35em;border-radius:.3em;cursor:pointer}
.anisync-result:hover{background:rgba(255,255,255,.08)}
.anisync-result img{width:34px;height:48px;object-fit:cover;border-radius:.2em;background:#333}
.anisync-check{display:flex;align-items:center;gap:.4em;font-size:.85em;opacity:.85;cursor:pointer}
.anisync-toast{position:fixed;left:50%;bottom:2em;transform:translate(-50%,20px);background:#02a9ff;color:#fff;padding:.7em 1.3em;border-radius:2em;z-index:100000;opacity:0;transition:all .3s;font-weight:600}
.anisync-toast.show{opacity:1;transform:translate(-50%,0)}
.anisync-msg{opacity:.8;padding:.5em 0}`;
        document.head.appendChild(style);
    }

    // ---------------------------------------------------------------- score widget
    function buildScoreWidget(container, format, initial) {
        let value = initial || 0;
        container.innerHTML = '';
        const listeners = [];
        const emit = () => listeners.forEach(fn => fn(value));

        let sync = () => {};
        if (format === 'POINT_5' || format === 'POINT_10' || format === 'POINT_3') {
            const max = format === 'POINT_5' ? 5 : format === 'POINT_3' ? 3 : 10;
            const wrap = document.createElement('div');
            wrap.className = 'anisync-stars' + (format === 'POINT_3' ? ' faces' : '');
            const icons = format === 'POINT_3' ? ['🙁', '😐', '🙂'] : null;
            const stars = [];
            const label = document.createElement('small');
            label.style.cssText = 'font-size:.45em;opacity:.7;align-self:center;margin-left:.4em';
            const render = (hover) => {
                const shown = hover != null ? hover : Math.round(value);
                stars.forEach((el, i) => el.classList.toggle('on', icons ? i + 1 === shown : i < shown));
                label.textContent = shown ? shown + '/' + max : '';
            };
            for (let i = 1; i <= max; i++) {
                const s = document.createElement('span');
                s.textContent = icons ? icons[i - 1] : '★';
                s.title = String(i);
                s.addEventListener('mouseenter', () => render(i));
                s.addEventListener('mouseleave', () => render());
                s.addEventListener('click', () => { value = Math.round(value) === i ? 0 : i; render(); emit(); });
                stars.push(s);
                wrap.appendChild(s);
            }
            wrap.appendChild(label);
            container.appendChild(wrap);
            sync = () => render();
            render();
        } else {
            const isDecimal = format === 'POINT_10_DECIMAL';
            const max = isDecimal ? 10 : 100;
            const step = isDecimal ? 0.1 : 1;
            const wrap = document.createElement('div');
            wrap.className = 'anisync-slider';
            wrap.innerHTML = `<input type="range" min="0" max="${max}" step="${step}"><input type="number" min="0" max="${max}" step="${step}">`;
            const [range, number] = wrap.querySelectorAll('input');
            sync = () => { range.value = number.value = value; };
            sync();
            range.addEventListener('input', () => { value = Number(range.value); number.value = value; emit(); });
            number.addEventListener('input', () => {
                value = Math.max(0, Math.min(max, Number(number.value) || 0));
                range.value = value; emit();
            });
            container.appendChild(wrap);
        }

        return {
            get value() { return value; },
            set(v) { value = v; sync(); emit(); },
            onChange(fn) { listeners.push(fn); }
        };
    }

    // ---------------------------------------------------------------- dialog
    function closeDialog() {
        const el = document.querySelector('.anisync-overlay');
        if (el) el.remove();
        document.removeEventListener('keydown', escHandler, true);
    }

    function escHandler(e) {
        if (e.key === 'Escape') { e.stopPropagation(); e.preventDefault(); closeDialog(); }
    }

    /**
     * @param {object} info  response of /Item or /Media
     * @param {object} opts  { itemId, promptTitle, onChange }
     */
    function openDialog(info, opts) {
        opts = opts || {};
        closeDialog();
        injectStyles();

        const overlay = document.createElement('div');
        overlay.className = 'anisync-overlay';
        overlay.addEventListener('mousedown', e => { if (e.target === overlay) closeDialog(); });
        const dialog = document.createElement('div');
        dialog.className = 'anisync-dialog';
        overlay.appendChild(dialog);
        document.body.appendChild(overlay);
        document.addEventListener('keydown', escHandler, true);

        const media = info.media;
        if (!media) {
            dialog.innerHTML = `<div class="anisync-body"><h2 style="margin-top:0">AniList</h2>
                <div class="anisync-msg">${esc(info.error === 'anilist_unreachable' ? T.unreachable : T.notLinked)}</div>
                ${info.isAdmin ? '' : `<div class="anisync-msg">${esc(T.askAdmin)}</div>`}
                <div class="anisync-link"></div>
                <div class="anisync-actions"><button class="anisync-btn" data-act="close">${esc(T.close)}</button></div></div>`;
            dialog.querySelector('[data-act=close]').onclick = closeDialog;
            if (info.isAdmin && opts.itemId) renderLinkSection(dialog.querySelector('.anisync-link'), info, opts, true);
            return;
        }

        const entry = media.mediaListEntry || null;
        const format = (info.viewer && info.viewer.mediaListOptions && info.viewer.mediaListOptions.scoreFormat) || 'POINT_10';
        const title = (media.title && (media.title.userPreferred || media.title.romaji || media.title.english)) || '';
        const total = media.episodes || null;
        const metaParts = [
            media.format && media.format.replace('_', ' '),
            media.seasonYear,
            total ? total + ' ' + T.episodes : null,
            media.averageScore ? T.average + ' ' + media.averageScore + '%' : null,
            media.nextAiringEpisode ? T.nextEp + ' ' + media.nextAiringEpisode.episode + ' · ' + new Date(media.nextAiringEpisode.airingAt * 1000).toLocaleDateString() : null
        ].filter(Boolean);

        dialog.innerHTML = `
            <div class="anisync-banner" style="${media.bannerImage ? `background-image:url('${esc(media.bannerImage)}')` : `background:${esc((media.coverImage && media.coverImage.color) || '#2b2d42')}`}"></div>
            <div class="anisync-head">
                <img src="${esc(media.coverImage && (media.coverImage.large || media.coverImage.medium))}" alt="">
                <div class="anisync-title">
                    <h2><a href="${esc(media.siteUrl)}" target="_blank" rel="noopener" title="${esc(T.open)}">${esc(title)}</a></h2>
                    <div class="anisync-meta">${esc(metaParts.join(' · '))}</div>
                </div>
            </div>
            <div class="anisync-body">
                ${opts.promptTitle ? `<div class="anisync-prompt">🎉 <b>${esc(T.finished)} ${esc(opts.promptTitle)}!</b><br>${esc(T.rateIt)}</div>` : ''}
                ${!entry ? `<div class="anisync-msg" style="padding-top:0">${esc(T.notOnList)}</div>` : ''}
                <div class="anisync-field" style="margin-bottom:.9em"><label>${esc(T.score)} <button class="anisync-clear" data-act="clear-score">✕</button></label><div class="anisync-score"></div></div>
                <div class="anisync-row">
                    <div class="anisync-field"><label>${esc(T.status)}</label>
                        <select data-f="status">${STATUSES.map(s => `<option value="${s}">${esc(T.statuses[s])}</option>`).join('')}</select></div>
                    <div class="anisync-field"><label>${esc(T.progress)}${total ? ' (/' + total + ')' : ''}</label>
                        <div class="anisync-progress"><input type="number" min="0" ${total ? `max="${total}"` : ''} data-f="progress"><button class="anisync-btn small" data-act="inc">+1</button></div></div>
                    <div class="anisync-field"><label>${esc(T.rewatches)}</label><input type="number" min="0" data-f="repeat"></div>
                </div>
                <div class="anisync-field"><label>${esc(T.notes)}</label><textarea data-f="notes"></textarea></div>
                <div style="display:flex;flex-wrap:wrap;gap:1em;margin-top:.6em">
                    <label class="anisync-check"><input type="checkbox" data-f="private"> ${esc(T.private)}</label>
                    <label class="anisync-check"><input type="checkbox" data-f="prompt"> ${esc(T.promptToggle)}</label>
                </div>
                <div class="anisync-actions">
                    ${entry ? `<button class="anisync-btn danger" data-act="delete">${esc(T.remove)}</button>` : `<button class="anisync-btn" data-act="planning">${esc(T.addPlanning)}</button>`}
                    <span class="spacer"></span>
                    <button class="anisync-btn" data-act="close">${opts.promptTitle ? esc(T.skip) : esc(T.close)}</button>
                    <button class="anisync-btn primary" data-act="save">${esc(T.save)}</button>
                </div>
                <div class="anisync-link"></div>
            </div>`;

        const $ = sel => dialog.querySelector(sel);
        const statusEl = $('[data-f=status]'), progressEl = $('[data-f=progress]'), repeatEl = $('[data-f=repeat]'),
            notesEl = $('[data-f=notes]'), privateEl = $('[data-f=private]'), promptEl = $('[data-f=prompt]');

        statusEl.value = entry ? entry.status : (opts.promptTitle ? 'COMPLETED' : 'CURRENT');
        progressEl.value = entry ? entry.progress || 0 : (opts.promptTitle && total ? total : 0);
        repeatEl.value = entry ? entry.repeat || 0 : 0;
        notesEl.value = entry ? entry.notes || '' : '';
        privateEl.checked = !!(entry && entry.private);
        promptEl.checked = localStorage.getItem(PROMPT_KEY) !== 'false';
        promptEl.onchange = () => localStorage.setItem(PROMPT_KEY, promptEl.checked ? 'true' : 'false');

        const score = buildScoreWidget($('.anisync-score'), format, entry ? entry.score : 0);
        let scoreTouched = false;
        score.onChange(() => { scoreTouched = true; });
        $('[data-act=clear-score]').onclick = () => score.set(0);

        statusEl.onchange = () => {
            if (statusEl.value === 'COMPLETED' && total) progressEl.value = total;
        };
        $('[data-act=inc]').onclick = () => {
            const next = (Number(progressEl.value) || 0) + 1;
            progressEl.value = total ? Math.min(total, next) : next;
            if (total && Number(progressEl.value) === total && statusEl.value === 'CURRENT') statusEl.value = 'COMPLETED';
            else if (statusEl.value === 'PLANNING') statusEl.value = 'CURRENT';
        };
        $('[data-act=close]').onclick = closeDialog;


        async function save(overrides) {
            const status = (overrides && overrides.status) || statusEl.value;
            const body = {
                mediaId: media.id,
                status,
                progress: Math.max(0, Number(progressEl.value) || 0),
                repeat: Math.max(0, Number(repeatEl.value) || 0),
                notes: notesEl.value,
                private: privateEl.checked
            };
            if (overrides && overrides.status === 'PLANNING') { body.progress = 0; }
            if (scoreTouched || entry) body.score = score.value;
            if ((status === 'CURRENT' || status === 'COMPLETED') && !(entry && hasDate(entry.startedAt)) && body.progress > 0) body.startedAt = today();
            if (status === 'COMPLETED' && !(entry && hasDate(entry.completedAt))) body.completedAt = today();

            dialog.querySelectorAll('button').forEach(b => b.disabled = true);
            try {
                await request('POST', 'AniSync/AniList/Entry', body);
                toast(T.saved);
                closeDialog();
                if (opts.onChange) opts.onChange();
            } catch (err) {
                dialog.querySelectorAll('button').forEach(b => b.disabled = false);
                toast(T.error + ': ' + err.message);
            }
        }

        $('[data-act=save]').onclick = () => save();
        const planning = $('[data-act=planning]');
        if (planning) planning.onclick = () => save({ status: 'PLANNING' });
        const del = $('[data-act=delete]');
        if (del) del.onclick = async () => {
            if (!confirm(T.removeConfirm)) return;
            try {
                await request('DELETE', 'AniSync/AniList/Entry/' + entry.id);
                toast(T.removed);
                closeDialog();
                if (opts.onChange) opts.onChange();
            } catch (err) { toast(T.error + ': ' + err.message); }
        };

        if (info.isAdmin && opts.itemId) renderLinkSection($('.anisync-link'), info, opts, false);
    }

    function renderLinkSection(container, info, opts, expanded) {
        const media = info.media;
        const title = media && media.title ? (media.title.userPreferred || media.title.romaji) : null;
        container.innerHTML = `
            ${media ? `<div>${esc(T.linkedTo)}: <b>${esc(title)}</b> <span style="opacity:.6">(${esc(T.source[info.source] || info.source)}${info.mappingTargetName ? ' · ' + esc(info.mappingTargetName) : ''})</span>
                <button class="anisync-btn small" data-act="change" style="margin-left:.4em">${esc(T.change)}</button>
                ${info.hasManualMapping ? `<button class="anisync-btn small" data-act="reset">${esc(T.resetLink)}</button>` : ''}</div>` : ''}
            <div class="anisync-search" style="${expanded ? '' : 'display:none'}">
                <input type="search" placeholder="${esc(T.search)}">
                <div class="anisync-results"></div>
            </div>`;
        const searchBox = container.querySelector('.anisync-search');
        const input = searchBox.querySelector('input');
        const results = searchBox.querySelector('.anisync-results');
        const change = container.querySelector('[data-act=change]');
        if (change) change.onclick = () => { searchBox.style.display = ''; input.focus(); };
        const reset = container.querySelector('[data-act=reset]');
        if (reset) reset.onclick = async () => {
            try {
                await request('DELETE', 'AniSync/AniList/Mapping/' + opts.itemId);
                closeDialog();
                if (opts.onChange) opts.onChange(true);
            } catch (err) { toast(T.error + ': ' + err.message); }
        };

        let timer = null;
        input.addEventListener('input', () => {
            clearTimeout(timer);
            const q = input.value.trim();
            if (q.length < 2) { results.innerHTML = ''; return; }
            timer = setTimeout(async () => {
                try {
                    const list = await request('GET', 'AniSync/AniList/Search?query=' + encodeURIComponent(q));
                    if (!list || !list.length) { results.innerHTML = `<div class="anisync-msg">${esc(T.noResults)}</div>`; return; }
                    results.innerHTML = list.map(m => `
                        <div class="anisync-result" data-id="${m.id}" data-title="${esc(m.title.userPreferred || m.title.romaji)}">
                            <img src="${esc(m.coverImage && m.coverImage.medium)}" alt="">
                            <div><div>${esc(m.title.userPreferred || m.title.romaji)}</div>
                            <div class="anisync-meta">${esc([m.format, m.seasonYear, m.episodes ? m.episodes + ' ' + T.episodes : null].filter(Boolean).join(' · '))}</div></div>
                        </div>`).join('');
                    results.querySelectorAll('.anisync-result').forEach(el => el.onclick = async () => {
                        try {
                            await request('POST', 'AniSync/AniList/Mapping', { itemId: opts.itemId, aniListId: Number(el.dataset.id), title: el.dataset.title });
                            toast(T.linkSaved);
                            closeDialog();
                            if (opts.onChange) opts.onChange(true);
                        } catch (err) { toast(T.error + ': ' + err.message); }
                    });
                } catch (err) { results.innerHTML = `<div class="anisync-msg">${esc(err.message)}</div>`; }
            }, 400);
        });
        if (expanded) setTimeout(() => input.focus(), 50);
    }

    // ---------------------------------------------------------------- details page
    let currentToken = 0;
    let lastItemId = null;

    function currentItemId() {
        const hash = location.hash || '';
        let query = null;
        if (/^#!?\/details/i.test(hash)) query = hash.slice(hash.indexOf('?') + 1);
        else if (/\/details$/i.test(location.pathname)) query = location.search.slice(1);
        if (!query) return null;
        return new URLSearchParams(query).get('id');
    }

    function visiblePage() {
        return document.querySelector('.itemDetailPage:not(.hide)') || document.querySelector('#itemDetailPage:not(.hide)');
    }

    function renderStrip(info, itemId) {
        const page = visiblePage();
        if (!page) return false;
        const anchor = page.querySelector('.mainDetailButtons') || page.querySelector('.detailPagePrimaryContainer');
        if (!anchor) return false;
        page.querySelectorAll('.anisync-strip').forEach(el => el.remove());

        const strip = document.createElement('div');
        strip.className = 'anisync-strip';
        strip.dataset.itemId = itemId;
        const media = info.media;
        const entry = media && media.mediaListEntry;
        const format = info.viewer && info.viewer.mediaListOptions && info.viewer.mediaListOptions.scoreFormat;
        let html = `<span class="anisync-chip brand">${ANILIST_ICON} AniList</span>`;
        if (!media) {
            html += `<span class="anisync-chip">${esc(info.error === 'anilist_unreachable' ? '⚠' : T.notLinked)}</span>`;
        } else if (!entry) {
            html += `<span class="anisync-chip">${esc(T.notOnList)}</span>`;
        } else {
            html += `<span class="anisync-chip">${esc(T.statuses[entry.status] || entry.status)}</span>`;
            html += `<span class="anisync-chip">★ ${esc(scoreLabel(entry.score, format))}</span>`;
            html += `<span class="anisync-chip">${esc(entry.progress || 0)}${media.episodes ? '/' + media.episodes : ''} ${esc(T.episodes)}</span>`;
        }
        if (media && media.averageScore) html += `<span class="anisync-chip" title="${esc(T.average)}">${esc(T.average)} ${media.averageScore}%</span>`;
        strip.innerHTML = html;
        strip.addEventListener('click', () => openDialog(info, { itemId, onChange: (relink) => refresh(true, relink) }));
        anchor.parentNode.insertBefore(strip, anchor.nextSibling);
        return true;
    }

    async function refresh(force, skipCache) {
        const itemId = currentItemId();
        if (!itemId || !client() || !client().accessToken()) { lastItemId = null; return; }
        const page = visiblePage();
        const existing = page && page.querySelector('.anisync-strip');
        if (!force && itemId === lastItemId && existing && existing.dataset.itemId === itemId) return;
        lastItemId = itemId;
        const token = ++currentToken;
        let info;
        try {
            info = await request('GET', 'AniSync/AniList/Item/' + itemId + (skipCache ? '?refresh=true' : ''));
        } catch (err) {
            return; // not an anime / plugin error: stay silent on the details page
        }
        if (token !== currentToken || currentItemId() !== itemId) return;
        if (!info || !info.supported || !info.authenticated) return;
        if (!info.linked && !info.isAdmin) return;
        injectStyles();
        // the page may still be rendering: retry for a few seconds until the buttons exist
        for (let i = 0; i < 20 && !renderStrip(info, itemId); i++) {
            await new Promise(r => setTimeout(r, 250));
            if (token !== currentToken) return;
        }
    }

    let debounce = null;
    function schedule() {
        clearTimeout(debounce);
        debounce = setTimeout(() => refresh(false), 300);
    }

    // ---------------------------------------------------------------- rating prompts
    let promptBusy = false;
    async function checkPrompts() {
        if (promptBusy || !client() || !client().accessToken() || document.querySelector('.anisync-overlay')) return;
        promptBusy = true;
        try {
            const prompts = await request('GET', 'AniSync/AniList/Prompts');
            if (!prompts || !prompts.length || localStorage.getItem(PROMPT_KEY) === 'false') return;
            for (const prompt of prompts) {
                const id = prompt.mediaId || prompt.MediaId;
                let info;
                try { info = await request('GET', 'AniSync/AniList/Media/' + id); } catch (e) { continue; }
                const entry = info && info.media && info.media.mediaListEntry;
                if (entry && entry.score > 0 && entry.status !== 'REPEATING') continue; // already rated
                const title = (info.media.title && (info.media.title.userPreferred || info.media.title.romaji)) || prompt.title || prompt.Title;
                openDialog(info, { promptTitle: title, onChange: () => refresh(true) });
                break; // one at a time
            }
        } catch (e) {
            /* plugin endpoint unavailable */
        } finally {
            promptBusy = false;
        }
    }

    // ---------------------------------------------------------------- boot
    function boot() {
        if (!client()) { setTimeout(boot, 500); return; }
        window.addEventListener('hashchange', schedule);
        window.addEventListener('popstate', schedule);
        document.addEventListener('viewshow', schedule);
        new MutationObserver(() => {
            const id = currentItemId();
            if (!id) return;
            const page = visiblePage();
            if (page && !page.querySelector('.anisync-strip') && page.querySelector('.mainDetailButtons')) schedule();
        }).observe(document.body, { childList: true, subtree: true });
        schedule();
        setInterval(checkPrompts, 30000);
        setTimeout(checkPrompts, 5000);
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
    else boot();
})();
