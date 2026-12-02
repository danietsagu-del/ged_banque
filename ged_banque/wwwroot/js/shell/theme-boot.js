// Runs in <head>, blocking, before the stylesheets, so that what it sets applies to the first paint:
// - the theme chosen in this browser (a dark page never flashes white); light is the default;
// - the names of the page transition, only while a navigation's view transition runs. A permanent view-transition-name would
//   make the content a stacking context and trap Bootstrap's modals under their backdrop. A modal that opens during the
//   transition (a page that shows one on load) ends the transition at once, so it is never covered.
(function () {
    var root = document.documentElement;
    try {
        if (localStorage.getItem("ged-theme") === "dark") root.setAttribute("data-theme", "dark");
    } catch (e) { /* storage refused (private window, policy): light */ }

    var running = null;
    function modalOpen() { return !!(document.body && document.body.classList.contains("modal-open")); }
    function during(transition) {
        if (!transition) return;
        // A skipped transition rejects these promises: nothing to report, the page is shown as is.
        transition.ready.catch(function () { });
        transition.updateCallbackDone.catch(function () { });
        // A page that opened its modal before the transition starts (on DOMContentLoaded) gets no transition at all.
        if (modalOpen()) { transition.skipTransition(); return; }
        running = transition;
        root.classList.add("ged-vt-page");
        transition.finished.finally(function () {
            root.classList.remove("ged-vt-page");
            if (running === transition) running = null;
        }).catch(function () { });
    }
    window.addEventListener("pageswap", function (e) { during(e.viewTransition); });
    window.addEventListener("pagereveal", function (e) { during(e.viewTransition); });
    document.addEventListener("show.bs.modal", function () { if (running) running.skipTransition(); });
})();
