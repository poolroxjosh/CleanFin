(() => {
    const playerPath = 'CleanFin/Playback/account/';
    const getField = (value, name) => value[name] ?? value[name[0].toUpperCase() + name.slice(1)];
    const menuText = 'CleanFin – User Settings';

    function showSettings(link) {
        if (window.ApiClient?.getCurrentUserId()) openPreferences(link);
    }

    function addMenuLinks() {
        const page = document.getElementById('myPreferencesMenuPage');
        const section = page?.querySelector('.verticalSection')
            ?? page?.querySelector('a[href*="/mypreferencesplayback"]')?.parentElement;
        if (section && !section.querySelector('[data-cleanfin-settings]')) {
            // A plain link works with Jellyfin's legacy custom-element shim and React layouts.
            const link = document.createElement('a');
            link.id = 'cleanfin-account-link';
            link.dataset.cleanfinSettings = '';
            link.href = '#/mypreferencesmenu';
            link.className = 'listItem-border emby-button';
            link.style.cssText = 'display:block;padding:0;margin:0';
            link.innerHTML = '<div class="listItem"><span class="material-icons listItemIcon listItemIcon-transparent tune" aria-hidden="true"></span><div class="listItemBody"><div class="listItemBodyText"></div></div></div>';
            link.querySelector('.listItemBodyText').textContent = menuText;
            link.onclick = event => {
                event.preventDefault();
                showSettings(link);
            };
            section.append(link);
        }

        const menu = document.getElementById('app-user-menu');
        const settings = menu?.querySelector('a[href*="/mypreferencesmenu"]');
        if (!settings || menu.querySelector('[data-cleanfin-settings]')) return;
        const link = document.createElement('a');
        link.dataset.cleanfinSettings = '';
        link.href = settings.href;
        link.className = settings.className;
        link.setAttribute('role', 'menuitem');
        link.tabIndex = -1;
        link.textContent = menuText;
        link.onclick = event => {
            event.preventDefault();
            const trigger = document.querySelector('[aria-controls="app-user-menu"]');
            link.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));
            showSettings(trigger || link);
        };
        settings.after(link);
    }

    async function request(path, method = 'GET', data, query, signal) {
        const response = await fetch(ApiClient.getUrl(path, query), {
            method, signal,
            headers: {
                Authorization: 'MediaBrowser Token="' + ApiClient.accessToken() + '"',
                ...(data === undefined ? {} : {'Content-Type': 'application/json'})
            },
            body: data === undefined ? undefined : JSON.stringify(data)
        });
        if (!response.ok) {
            const message = await response.text();
            throw Error(message && message.length < 250 && !/^[<{]/.test(message)
                ? message.replace(/^"|"$/g, '')
                : 'CleanFin request failed (' + response.status + ').');
        }
        return response.status === 204 ? null : response.json();
    }

    function openPreferences(link) {
        if (document.getElementById('cleanfin-account-page')) return;
        const account = ApiClient.getCurrentUserId();
        const session = new AbortController();
        const dialog = document.createElement('dialog');
        dialog.id = 'cleanfin-account-page';
        dialog.setAttribute('aria-labelledby', 'cleanfin-account-heading');
        dialog.style.cssText = 'box-sizing:border-box;width:min(48rem,96vw);max-height:92dvh;padding:clamp(1rem,4vw,2rem);border:1px solid #657180;border-radius:.75rem;background:var(--theme-background-color,#151b25);color:var(--primary-text-color,#f0f2f5);';
        dialog.innerHTML = `
            <header style="display:flex;gap:1rem;align-items:center;justify-content:space-between">
                <h1 id="cleanfin-account-heading" style="margin:0;font-size:1.6rem">CleanFin settings</h1>
                <button type="button" class="raised emby-button" data-part="close">Close</button>
            </header>
            <form data-part="settings">
                <p><label><input type="checkbox" data-part="enabled" disabled> Enable content filtering</label></p>
                <fieldset data-part="words" disabled style="border:0;padding:0;margin:1rem 0">
                    <legend>Words to filter</legend>
                    <div data-part="word-list" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(8rem,1fr));gap:.7rem;margin-top:.6rem"></div>
                </fieldset>
                <button class="raised button-submit emby-button" type="submit" data-part="save" disabled>Save preferences</button>
                <p role="status" data-part="settings-status"></p>
            </form>
            <section>
                <h2>Watch with CleanFin</h2>
                <p>Your preferences apply when you start a video here.</p>
                <form data-part="search-form" style="display:flex;flex-wrap:wrap;align-items:end;gap:.5rem">
                    <label style="flex:1 1 16rem">Movie or episode
                        <input type="search" data-part="search" required style="display:block;box-sizing:border-box;width:100%;padding:.5rem">
                    </label>
                    <button class="raised emby-button" type="submit">Search</button>
                </form>
                <p data-part="title-row" hidden>
                    <label>Title <select data-part="title"></select></label>
                    <a data-part="open-title">Open in Jellyfin</a>
                </p>
                <p data-part="track-row" hidden><label>Video version and audio track <select data-part="track"></select></label></p>
                <p>
                    <button class="raised button-submit emby-button" type="button" data-part="play" hidden>Prepare filtered video</button>
                    <button class="raised emby-button" type="button" data-part="cancel" hidden>Cancel preparation</button>
                </p>
                <p role="status" data-part="play-status"></p>
                <video controls preload="none" data-part="video" hidden style="width:100%"></video>
            </section>`;
        document.body.append(dialog);

        const part = name => dialog.querySelector('[data-part="' + name + '"]');
        const tell = (name, text) => { part(name + '-status').textContent = text; };
        const send = (path, method, data, query) => {
            if (ApiClient.getCurrentUserId() !== account) {
                dialog.close();
                throw Error('Your Jellyfin account changed.');
            }
            return request(path, method, data, query, session.signal);
        };
        let saved = null, selected = null, job = null, timer = null, operation = 0, preparing = false;
        const player = part('video');

        function showPreparation(active) {
            preparing = active;
            part('cancel').hidden = !active || !job;
            part('play').disabled = active;
        }

        function cancelJob(id) {
            if (id && ApiClient.getCurrentUserId() === account)
                request(playerPath + 'jobs/' + id, 'DELETE').catch(() => {});
        }

        function clearPlayer() {
            operation++;
            clearTimeout(timer);
            if (preparing) cancelJob(job);
            job = null;
            showPreparation(false);
            player.pause();
            player.removeAttribute('src');
            player.load();
            player.hidden = true;
        }

        function close() {
            clearPlayer();
            session.abort();
            window.removeEventListener('hashchange', close);
            dialog.remove();
            if (link.isConnected) link.focus();
        }

        part('close').onclick = () => dialog.close();
        dialog.addEventListener('close', close, {once: true});
        window.addEventListener('hashchange', close);
        dialog.showModal();

        function showPreferences(data) {
            saved = data.preferences;
            part('enabled').checked = saved.enabled;
            part('enabled').disabled = false;
            part('words').disabled = !saved.enabled;
            part('save').disabled = false;
            part('word-list').replaceChildren(...data.words.map(word => {
                const label = document.createElement('label');
                const toggle = document.createElement('input');
                toggle.type = 'checkbox';
                toggle.value = word.id;
                toggle.checked = !saved.disabledWords.includes(word.id);
                label.append(toggle, ' ' + word.label);
                return label;
            }));
        }

        send('CleanFin/Preferences').then(showPreferences).catch(error => tell('settings', error.message));
        part('enabled').onchange = () => { part('words').disabled = !part('enabled').checked; };
        part('settings').onsubmit = async event => {
            event.preventDefault();
            part('save').disabled = true;
            const preferences = {
                enabled: part('enabled').checked,
                disabledWords: [...part('word-list').querySelectorAll('input:not(:checked)')].map(input => input.value)
            };
            try {
                await send('CleanFin/Preferences', 'PUT', preferences);
                saved = preferences;
                tell('settings', 'Preferences saved.');
                if (selected) loadTracks();
            } catch (error) { tell('settings', error.message); }
            finally { part('save').disabled = false; }
        };

        async function loadTracks() {
            clearPlayer();
            const current = operation;
            const id = selected;
            part('open-title').href = '#/details?id=' + encodeURIComponent(id);
            part('track-row').hidden = true;
            part('play').hidden = true;
            if (!saved?.enabled) {
                tell('play', 'Enable filtering and save your preferences to watch here.');
                return;
            }
            tell('play', 'Checking for a verified record…');
            try {
                const sources = await send(playerPath + id);
                if (current !== operation) return;
                const tracks = sources.flatMap(source => source.tracks.map(track =>
                    new Option(source.name + ' · ' + track.label, source.id + '/' + track.index)));
                part('track').replaceChildren(...tracks);
                part('track-row').hidden = tracks.length === 0;
                part('play').hidden = tracks.length === 0;
                tell('play', tracks.length ? '' : 'No verified record matches your filtering preferences for this title.');
            } catch (error) { if (current === operation) tell('play', error.message); }
        }

        part('search-form').onsubmit = async event => {
            event.preventDefault();
            clearPlayer();
            const current = operation;
            selected = null;
            part('track-row').hidden = part('title-row').hidden = part('play').hidden = true;
            tell('play', 'Searching…');
            try {
                const result = await send('Items', 'GET', undefined, {
                    UserId: account, IncludeItemTypes: 'Movie,Episode', Recursive: true,
                    SearchTerm: part('search').value.trim(), Limit: 40
                });
                if (current !== operation) return;
                const titles = getField(result, 'items') || [];
                part('title').replaceChildren(...titles.map(item => new Option(
                    [getField(item, 'seriesName'), getField(item, 'name'), getField(item, 'productionYear')].filter(Boolean).join(' · '),
                    getField(item, 'id')
                )));
                part('title-row').hidden = !titles.length;
                if (!titles.length) tell('play', 'No matching titles in your library.');
                else {
                    selected = part('title').value;
                    loadTracks();
                }
            } catch (error) { if (current === operation) tell('play', error.message); }
        };

        part('title').onchange = () => {
            selected = part('title').value;
            loadTracks();
        };
        part('track').onchange = () => { clearPlayer(); tell('play', ''); };

        function updateJob(data, current) {
            if (current !== operation) return;
            job = data.id;
            showPreparation(data.state === 'preparing');
            if (data.state === 'ready') {
                player.src = ApiClient.getUrl('CleanFin/Playback/media/' + job);
                player.hidden = false;
                tell('play', 'Ready to play.');
                player.play().catch(() => {});
            } else if (preparing) {
                tell('play', 'Preparing filtered video… ' + Math.round(data.progress * 100) + '%');
                timer = setTimeout(async () => {
                    try { updateJob(await send(playerPath + 'jobs/' + data.id), current); }
                    catch (error) {
                        if (current === operation) { showPreparation(false); tell('play', error.message); }
                    }
                }, 1500);
            } else {
                tell('play', data.state === 'cancelled' ? 'Preparation cancelled.' : 'CleanFin could not prepare this video.');
            }
        }

        part('play').onclick = async () => {
            clearPlayer();
            const current = operation;
            showPreparation(true);
            tell('play', 'Starting preparation…');
            try {
                const data = await send(playerPath + selected + '/' + part('track').value, 'POST');
                if (current === operation) updateJob(data, current);
                else if (data.state === 'preparing') cancelJob(data.id);
            } catch (error) {
                if (current === operation) { showPreparation(false); tell('play', error.message); }
            }
        };

        part('cancel').onclick = () => { clearPlayer(); tell('play', 'Preparation cancelled.'); };
    }

    addMenuLinks();
    new MutationObserver(addMenuLinks).observe(document.body, {childList: true, subtree: true, attributes: true,
        attributeFilter: ['id', 'href']});
    window.addEventListener('hashchange', addMenuLinks);
})();
