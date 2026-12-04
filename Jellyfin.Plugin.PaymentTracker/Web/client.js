/* Payment Tracker: Hinweis-Kasten im Jellyfin-Web-Client.
   Wird über das Plugin File Transformation in die index.html eingetragen.
   Ruft nur den eigenen Status des angemeldeten Nutzers ab (PaymentTracker/MyBanner). */
(function () {
    'use strict';
    if (window.__ptClientLoaded) { return; }
    window.__ptClientLoaded = true;

    var CHECK_MS = 10000;
    var REFRESH_MS = 5 * 60 * 1000;
    var DISMISS_MS = 12 * 60 * 60 * 1000;
    var box = null, lastUser = null, lastFetch = 0;

    function g(o, k) { var v = o[k]; return v !== undefined ? v : o[k.charAt(0).toLowerCase() + k.slice(1)]; }
    function client() { return window.ApiClient; }
    function userId() {
        var c = client();
        try {
            return (c && c.accessToken && c.accessToken() && c.getCurrentUserId) ? (c.getCurrentUserId() || null) : null;
        } catch (e) { return null; }
    }
    function key(uid) { return 'ptDismiss-' + uid; }
    function dismissed(uid) {
        try { return Number(localStorage.getItem(key(uid)) || 0) > Date.now(); } catch (e) { return false; }
    }
    function dismiss(uid) {
        try { localStorage.setItem(key(uid), String(Date.now() + DISMISS_MS)); } catch (e) { /* egal */ }
    }
    function remove() {
        if (box && box.parentNode) { box.parentNode.removeChild(box); }
        box = null;
    }

    function render(uid, st) {
        var blocked = !!g(st, 'Blocked');
        if (!g(st, 'Show') || (!blocked && dismissed(uid))) { remove(); return; }
        remove();
        box = document.createElement('div');
        box.id = 'ptBanner';
        box.setAttribute('role', 'alert');
        box.style.cssText = 'position:fixed;left:50%;bottom:1.2em;transform:translateX(-50%);width:min(94vw,38em);' +
            'z-index:100000;color:#fff;border-radius:10px;padding:.9em 1.1em;box-shadow:0 6px 24px rgba(0,0,0,.45);' +
            'font-size:1em;line-height:1.4;box-sizing:border-box;background:' + (blocked ? '#b71c1c' : '#c25e00');

        var title = document.createElement('div');
        title.style.cssText = 'font-weight:700;margin-bottom:.25em';
        title.textContent = g(st, 'Header') || 'Zahlungserinnerung';
        box.appendChild(title);

        var text = document.createElement('div');
        text.textContent = g(st, 'Message') || '';
        box.appendChild(text);

        if (blocked && g(st, 'BlockMessage')) {
            var b = document.createElement('div');
            b.style.cssText = 'margin-top:.4em;font-weight:600';
            b.textContent = g(st, 'BlockMessage');
            box.appendChild(b);
        }

        if (!blocked) {
            var btn = document.createElement('button');
            btn.type = 'button';
            btn.textContent = 'Ausblenden';
            btn.style.cssText = 'margin-top:.6em;background:rgba(255,255,255,.2);color:#fff;border:0;border-radius:6px;padding:.4em .9em;font:inherit;cursor:pointer';
            btn.addEventListener('click', function () { dismiss(uid); remove(); });
            box.appendChild(btn);
        }

        document.body.appendChild(box);
    }

    function refresh(force) {
        var uid = userId();
        if (!uid) { remove(); lastUser = null; return; }
        if (uid !== lastUser) { remove(); lastUser = uid; force = true; }
        if (!force && Date.now() - lastFetch < REFRESH_MS) { return; }
        lastFetch = Date.now();
        var c = client();
        c.ajax({ type: 'GET', url: c.getUrl('PaymentTracker/MyBanner'), dataType: 'json' }).then(function (st) {
            if (userId() === uid) { render(uid, st); }
        }, function () { /* Server nicht erreichbar oder Plugin fehlt: kein Hinweis */ });
    }

    setInterval(function () { refresh(false); }, CHECK_MS);
    setTimeout(function () { refresh(true); }, 2000);
    document.addEventListener('visibilitychange', function () {
        if (!document.hidden && Date.now() - lastFetch > 60000) { refresh(true); }
    });
}());
