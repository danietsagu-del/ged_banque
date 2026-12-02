// The title of a document morphs from its row or card (Documents/Index) into the h1 of its page (Documents/Details): a
// cross-document view transition. The name is set on ONE element on each side, and only while the transition runs (a permanent
// view-transition-name would trap Bootstrap's modals; same rule as js/shell/theme-boot.js). Nothing here under reduced motion.
// The marker between the two pages is the destination address kept in sessionStorage; it is consumed on arrival.
(function () {
    var CLASS = "ged-vt-doc-title";
    var KEY = "ged-doc-title-morph";
    var reduced = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    if (reduced) return;

    function clear() {
        var named = document.querySelectorAll("." + CLASS);
        for (var i = 0; i < named.length; i++) named[i].classList.remove(CLASS);
    }
    function remember(value) {
        try { if (value) sessionStorage.setItem(KEY, value); else sessionStorage.removeItem(KEY); } catch (e) { /* no marker: no morph */ }
    }
    function recall() {
        try { var v = sessionStorage.getItem(KEY); sessionStorage.removeItem(KEY); return v; } catch (e) { return null; }
    }
    function release(transition) {
        if (transition && transition.finished) transition.finished.then(clear, clear);
    }

    // Leaving the list: the title of the row (or card) whose "Voir" link goes where the navigation goes.
    window.addEventListener("pageswap", function (e) {
        remember(null);
        if (!e.viewTransition || !e.activation || !e.activation.entry || !e.activation.entry.url) return;
        var target = new URL(e.activation.entry.url);
        if (target.origin !== location.origin) return;
        var links = document.querySelectorAll(".ged-cell-open a[href]");
        for (var i = 0; i < links.length; i++) {
            var href = new URL(links[i].href, location.href);
            if (href.pathname !== target.pathname || href.search !== target.search) continue;
            var row = links[i].closest("tr");
            var title = row ? row.querySelector(".ged-list-doc__title") : null;
            if (!title || !title.getClientRects().length) return;
            title.classList.add(CLASS);
            remember(target.pathname + target.search);
            release(e.viewTransition);
            return;
        }
    });

    // Arriving on the document page: the h1, only when this very page is where the list was heading.
    window.addEventListener("pagereveal", function (e) {
        var marker = recall();
        if (!e.viewTransition || !marker || marker !== location.pathname + location.search) return;
        var h1 = document.querySelector(".ged-doc-head h1");
        if (!h1) return;
        h1.classList.add(CLASS);
        release(e.viewTransition);
    });

    // A page restored from the back/forward cache never keeps a name.
    window.addEventListener("pageshow", clear);
})();
