// Light / dark theme switch (top bar button, and the palette's action through window.gedTheme.toggle).
// The new theme is revealed by a circle growing from the button (View Transitions); instant when motion is reduced or the
// browser has no View Transitions. The choice is kept in this browser only (localStorage "ged-theme").
(function () {
    var root = document.documentElement;

    function current() { return root.getAttribute("data-theme") === "dark" ? "dark" : "light"; }

    function label() {
        var dark = current() === "dark";
        document.querySelectorAll("[data-theme-toggle]").forEach(function (button) {
            button.setAttribute("aria-label", dark ? "Passer au thème clair" : "Passer au thème sombre");
            var icon = button.querySelector("i");
            if (icon) icon.className = dark ? "bi bi-sun" : "bi bi-moon-stars";
        });
    }

    function apply(theme) {
        if (theme === "dark") root.setAttribute("data-theme", "dark");
        else root.removeAttribute("data-theme");
        try { localStorage.setItem("ged-theme", theme); } catch (e) { /* not remembered: still applied to this page */ }
        label();
    }

    function reducedMotion() { return window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches; }

    // x, y: where the circle starts (the button's centre); the window's top right corner otherwise.
    function toggle(x, y) {
        var next = current() === "dark" ? "light" : "dark";
        if (!document.startViewTransition || reducedMotion()) { apply(next); return; }

        if (typeof x !== "number") { x = window.innerWidth - 60; y = 30; }
        var radius = Math.hypot(Math.max(x, window.innerWidth - x), Math.max(y, window.innerHeight - y));
        root.classList.add("ged-vt-theme");
        var transition = document.startViewTransition(function () { apply(next); });
        transition.ready.then(function () {
            root.animate(
                { clipPath: ["circle(0 at " + x + "px " + y + "px)", "circle(" + radius + "px at " + x + "px " + y + "px)"] },
                { duration: 650, easing: "cubic-bezier(.16, 1, .3, 1)", pseudoElement: "::view-transition-new(root)" });
        }).catch(function () { /* the transition was skipped: the theme is applied anyway */ });
        transition.finished.finally(function () { root.classList.remove("ged-vt-theme"); }).catch(function () { });
    }

    window.gedTheme = { toggle: toggle, current: current };

    document.addEventListener("click", function (e) {
        var button = e.target.closest ? e.target.closest("[data-theme-toggle]") : null;
        if (!button) return;
        var box = button.getBoundingClientRect();
        toggle(box.left + box.width / 2, box.top + box.height / 2);
    });

    label();
})();
