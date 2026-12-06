(() => {
    const menuText = 'CleanFin';
    const pendingSaves = new Map();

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

    function createDialog(title) {
        const dialog = document.createElement('dialog');
        dialog.setAttribute('aria-label', title);
        dialog.style.cssText = 'box-sizing:border-box;width:min(43rem,96vw);max-height:92dvh;padding:clamp(1rem,4vw,2rem);border:1px solid #657180;border-radius:.75rem;background:var(--theme-background-color,#151b25);color:var(--primary-text-color,#f0f2f5);';
        document.body.append(dialog);
        return dialog;
    }

    function openPreferences(link) {
        if (document.getElementById('cleanfin-account-page')) return;
        const account = ApiClient.getCurrentUserId();
        const dialog = createDialog('CleanFin Settings');
        dialog.id = 'cleanfin-account-page';
        dialog.innerHTML = `
            <header style="display:flex;align-items:center;justify-content:space-between;gap:1rem">
                <h1 style="margin:0;font-size:1.6rem">CleanFin Settings</h1>
                <button type="button" class="raised emby-button" data-part="close">Close</button>
            </header>
            <p><label><input type="checkbox" data-part="enabled" disabled> Enable content filtering</label></p>
            <div data-part="words" hidden style="margin:1rem 0"></div>
            <p role="status" data-part="status"></p>`;
        const part = name => dialog.querySelector('[data-part="' + name + '"]');
        const enabled = part('enabled');
        const words = part('words');
        const status = part('status');
        const inputs = new Map();
        let pending = null;
        let saving = null;

        function active() {
            return window.ApiClient?.getCurrentUserId() === account;
        }

        function save() {
            pending = {
                enabled: enabled.checked,
                variantVersion: 1,
                disabledWords: [...inputs].filter(([, input]) => !input.checked).map(([id]) => id)
            };
            status.textContent = 'Saving…';
            if (saving) return;
            saving = (async () => {
                await pendingSaves.get(account);
                while (pending && active()) {
                    const value = pending;
                    pending = null;
                    try {
                        await request('CleanFin/Preferences', 'PUT', value);
                        if (!pending) status.textContent = 'Saved';
                    } catch (error) {
                        if (!pending) status.textContent = 'Could not save. Change a setting to retry. ' + error.message;
                    }
                }
            })().finally(() => {
                if (pendingSaves.get(account) === saving) pendingSaves.delete(account);
                saving = null;
            });
            pendingSaves.set(account, saving);
        }

        function toggle(label, checked) {
            const wrapper = document.createElement('label');
            const input = document.createElement('input');
            input.type = 'checkbox';
            input.checked = checked;
            wrapper.append(input, ' ' + label);
            return [wrapper, input];
        }

        function addGroup(group, entries, disabled) {
            const container = document.createElement('fieldset');
            container.style.cssText = 'border:0;border-top:1px solid #657180;margin:1rem 0;padding:.5rem 0';
            const children = document.createElement('div');
            children.style.cssText = 'display:grid;grid-template-columns:repeat(auto-fit,minmax(10rem,1fr));gap:.65rem;margin:.5rem 0';
            const legend = document.createElement('legend');
            const [heading, parent] = toggle(entries.find(word => word.id === group)?.label || group, false);
            legend.append(heading);
            container.append(legend, children);
            const groupInputs = entries.map(word => {
                const [label, input] = toggle(word.label, !disabled.has(word.id));
                children.append(label);
                inputs.set(word.id, input);
                input.onchange = () => { updateParent(); save(); };
                return input;
            });
            function updateParent() {
                const checked = groupInputs.filter(input => input.checked).length;
                parent.checked = checked === groupInputs.length;
                parent.indeterminate = checked > 0 && checked < groupInputs.length;
            }
            parent.onchange = () => {
                for (const input of groupInputs) input.checked = parent.checked;
                updateParent();
                save();
            };
            updateParent();

            words.append(container);
        }

        enabled.onchange = () => {
            words.hidden = !enabled.checked;
            save();
        };
        part('close').onclick = () => dialog.close();
        dialog.addEventListener('close', () => {
            dialog.remove();
            if (link.isConnected) link.focus();
        }, {once:true});
        dialog.showModal();
        Promise.resolve(pendingSaves.get(account)).then(() => active() ? request('CleanFin/Preferences') : null).then(data => {
            if (!data || !dialog.isConnected || !active()) return;
            const groups = new Map();
            for (const word of data.words) {
                if (!groups.has(word.group)) groups.set(word.group, []);
                groups.get(word.group).push(word);
            }
            const disabled = new Set(data.preferences.disabledWords);
            for (const [id, entries] of groups) addGroup(id, entries, disabled);
            enabled.checked = data.preferences.enabled;
            enabled.disabled = false;
            words.hidden = !enabled.checked;
        }).catch(error => { status.textContent = error.message; });
    }

    let warning = null;
    function watchAnyway() {
        warning?.close('back');
        const dialog = createDialog('Filtering unavailable');
        warning = dialog;
        dialog.innerHTML = `<h2>Filtering unavailable</h2>
            <p>CleanFin could not filter this version and audio track. This video may contain content you chose to filter.</p>
            <div style="display:flex;flex-wrap:wrap;gap:.7rem">
                <button type="button" class="raised emby-button" value="back" autofocus>Go back</button>
                <button type="button" class="raised emby-button" value="watch">Watch anyway</button>
            </div>`;
        for (const button of dialog.querySelectorAll('button')) button.onclick = () => dialog.close(button.value);
        return new Promise(resolve => {
            dialog.addEventListener('close', () => {
                resolve(dialog.returnValue === 'watch');
                dialog.remove();
                if (warning === dialog) warning = null;
            }, {once:true});
            dialog.showModal();
        });
    }

    function dismissCanceledPlaybackAlert() {
        // Jellyfin Web 12.4 shows a generic alert for any rejected playback
        // negotiation, including an Axios cancellation. Close only the new
        // single-button alert created in response to this canceled request.
        const selector = '.dialogContainer .formDialog';
        const before = new Set(document.querySelectorAll(selector));
        const observer = new MutationObserver(() => {
            for (const dialog of document.querySelectorAll(selector)) {
                if (before.has(dialog) || !dialog.classList.contains('opened')) continue;
                const buttons = dialog.querySelectorAll('.formDialogFooter button[data-id]');
                if (buttons.length === 1 && buttons[0].dataset.id === 'ok') {
                    observer.disconnect();
                    buttons[0].click();
                    return;
                }
            }
        });
        observer.observe(document.body, {childList: true, subtree: true, attributes: true, attributeFilter: ['class']});
        window.setTimeout(() => observer.disconnect(), 800);
    }

    const installed = new WeakSet();
    function installPlaybackHook() {
        const client = window.ApiClient;
        const axios = client?._sdk?.axiosInstance;
        if (!axios?.interceptors || installed.has(axios)) return;
        installed.add(axios);
        const isPlayback = config => {
            if (config?.method?.toLowerCase() !== 'post'
                || !/\/Items\/[0-9a-f-]{32,36}\/PlaybackInfo(?:[?#]|$)/i.test(config.url || '')) return false;
            try {
                const data = typeof config.data === 'string' ? JSON.parse(config.data) : config.data;
                return data?.IsPlayback === true || data?.isPlayback === true;
            } catch { return false; }
        };
        axios.interceptors.request.use(async config => {
            if (!isPlayback(config)) return config;
            await pendingSaves.get(client.getCurrentUserId());
            if (!config.headers.get('X-CleanFin-Playback')) config.headers.set('X-CleanFin-Playback', 'filter');
            return config;
        });
        axios.interceptors.response.use(async response => {
            if (response.headers['x-cleanfin-status'] !== 'unavailable' || !isPlayback(response.config)) return response;
            const account = client.getCurrentUserId();
            if (await watchAnyway() && window.ApiClient?.getCurrentUserId() === account && !response.config.signal?.aborted) {
                response.config.headers.set('X-CleanFin-Playback', 'allow-unfiltered');
                return axios.request(response.config);
            }
            dismissCanceledPlaybackAlert();
            throw Object.assign(new Error('Playback canceled'), {code:'ERR_CANCELED', __CANCEL__:true});
        });
    }

    function refresh() {
        addMenuLinks();
        installPlaybackHook();
    }
    refresh();
    new MutationObserver(refresh).observe(document.body, {childList: true, subtree: true, attributes: true,
        attributeFilter: ['id', 'href']});
    window.addEventListener('hashchange', refresh);
    window.addEventListener('pointerdown', installPlaybackHook, true);
    window.addEventListener('keydown', installPlaybackHook, true);
})();
