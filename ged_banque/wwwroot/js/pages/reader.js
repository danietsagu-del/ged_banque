// The reading page (Documents/Previsualiser): the reading thread and the immersive mode.
// It only uses the hooks of the viewer: [data-ged-viewer], .ged-viewer__pages and the event ged:read-progress.
// No innerHTML, and no listener on the window's scroll: the progress comes from the viewer, measured on its own scrolling container.
(function () {
    var html = document.documentElement;
    var NS = "http://www.w3.org/2000/svg";

    // ---------- Reading thread: the bar follows maxFraction, the status text is spoken at most every 10 % ----------
    var thread = document.querySelector("[data-reader-thread]");
    var status = document.querySelector("[data-reader-status]");
    var bar = thread ? thread.querySelector(".ged-read-thread__bar") : null;
    var spokenStep = 0;
    var measured = false;

    function onProgress(e) {
        var d = e.detail;
        if (!d || !Number.isFinite(d.maxFraction)) return;
        var fraction = Math.max(0, Math.min(1, d.maxFraction));
        if (d.reachedEnd === true) fraction = 1;
        if (bar) bar.style.setProperty("--ged-read", String(fraction));
        if (!status) return;
        var step = Math.floor(fraction * 10) * 10;
        // The first measure is what the page shows on arrival: it sets the baseline silently (a short document is not "finished" on load).
        if (!measured) { measured = true; spokenStep = step; return; }
        if (step > spokenStep) {
            spokenStep = step;
            status.textContent = step >= 100 ? "Lecture : fin du document atteinte." : "Lecture : " + step + " % du document.";
        }
    }
    document.addEventListener("ged:read-progress", onProgress);

    // ---------- Immersive mode: a class on <html>, not remembered; the button and the key F toggle, Esc leaves ----------
    var button = document.querySelector("[data-reader-immersive]");
    var CLASS = "ged-immersive";

    function overlayOpen() {
        return !!(document.body.classList.contains("modal-open") || document.querySelector("dialog[open], .modal.show, .dropdown-menu.show"));
    }
    function typing() {
        var a = document.activeElement;
        return !!(a && (a.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(a.tagName)));
    }
    function say(text) { if (status) status.textContent = text; }

    function setImmersive(on, fromKey) {
        if (html.classList.contains(CLASS) === on) return;
        html.classList.toggle(CLASS, on);
        if (button) button.setAttribute("aria-pressed", on ? "true" : "false");
        say(on ? "Lecture immersive activée. Échap pour quitter." : "Lecture immersive désactivée.");
        // From the keyboard shortcut the focus goes to the pages so the arrows scroll them; the button keeps its focus otherwise.
        var pages = document.querySelector("[data-ged-viewer] .ged-viewer__pages");
        if (on && fromKey && pages) pages.focus({ preventScroll: true });
        // Leaving from the keyboard: the button is the stable place to continue from.
        if (!on && fromKey && button && pages && pages.contains(document.activeElement)) button.focus({ preventScroll: true });
    }

    if (button) {
        button.hidden = false;
        button.addEventListener("click", function () { setImmersive(!html.classList.contains(CLASS), false); });
    }
    document.addEventListener("keydown", function (e) {
        if (!button || e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey) return;
        if (e.key === "Escape" && html.classList.contains(CLASS) && !overlayOpen()) {
            e.preventDefault();
            setImmersive(false, true);
        } else if ((e.key === "f" || e.key === "F") && !e.shiftKey && !e.repeat && !typing() && !overlayOpen()) {
            e.preventDefault();
            setImmersive(!html.classList.contains(CLASS), true);
        }
    });

    // A page restored from the back-forward cache comes back in the normal layout, like a fresh visit.
    window.addEventListener("pageshow", function (e) {
        if (!e.persisted || !html.classList.contains(CLASS)) return;
        html.classList.remove(CLASS);
        if (button) button.setAttribute("aria-pressed", "false");
    });

})();
