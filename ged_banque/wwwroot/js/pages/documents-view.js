// Lists of documents: table or cards (remembered in this browser; cards by default on a narrow screen), and "/" to reach the search field.
(function () {
    var zone = document.getElementById("zoneResultats");
    var switcher = document.querySelector("[data-list-view-switch]");
    var KEY = "ged-list-view";

    if (zone && switcher) {
        var buttons = switcher.querySelectorAll("button[data-view]");
        var apply = function (view) {
            if (view !== "cards") view = "table";
            zone.setAttribute("data-list-view", view);
            for (var i = 0; i < buttons.length; i++) {
                buttons[i].setAttribute("aria-pressed", buttons[i].getAttribute("data-view") === view ? "true" : "false");
            }
        };
        var saved = null;
        try { saved = localStorage.getItem(KEY); } catch (e) { /* storage refused: the default */ }
        // No choice made yet: cards on a narrow screen, where a wide table would scroll sideways.
        if (saved === null && window.matchMedia && window.matchMedia("(max-width: 760px)").matches) saved = "cards";
        apply(saved);
        switcher.hidden = false;
        switcher.addEventListener("click", function (e) {
            var button = e.target.closest ? e.target.closest("button[data-view]") : null;
            if (!button) return;
            var view = button.getAttribute("data-view");
            apply(view);
            try { localStorage.setItem(KEY, view); } catch (e2) { /* not remembered */ }
        });
    }

    // "/" focuses the search field, unless the person is already typing somewhere.
    var search = document.querySelector("[data-list-search]");
    if (search) {
        document.addEventListener("keydown", function (e) {
            if (e.key !== "/" || e.ctrlKey || e.metaKey || e.altKey || e.defaultPrevented) return;
            var active = document.activeElement;
            var typing = active && (active.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(active.tagName));
            if (typing || document.querySelector("dialog[open], .modal.show")) return;
            e.preventDefault();
            search.focus();
            search.select();
        });
    }
    // The "Dates" panel (a <details>) closes on a click anywhere else on the page, and on Escape.
    var closeDates = function (except) {
        var open = document.querySelectorAll("details.ged-list-more[open]");
        for (var i = 0; i < open.length; i++) {
            if (open[i] !== except) open[i].removeAttribute("open");
        }
    };
    document.addEventListener("click", function (e) {
        closeDates(e.target.closest ? e.target.closest("details.ged-list-more") : null);
    });
    document.addEventListener("keydown", function (e) {
        if (e.key !== "Escape") return;
        var open = document.querySelector("details.ged-list-more[open]");
        if (!open) return;
        open.removeAttribute("open");
        var summary = open.querySelector("summary");
        if (summary) summary.focus();
    });
})();
