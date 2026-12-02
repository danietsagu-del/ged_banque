// Command palette (Ctrl K or the top bar's search button): search the documents, open a page of the menu, run an action.
// The pages are read from the sidebar, which the server already filtered by role: the palette never offers more than the menu.
// What is typed is only ever put in the page as text (textContent), never as HTML.
(function () {
    var dialog = document.getElementById("gedPalette");
    if (!dialog || typeof dialog.showModal !== "function") return; // no <dialog>: the search form stays

    var input = dialog.querySelector(".ged-palette__input");
    var list = dialog.querySelector(".ged-palette__list");
    var items = [], selected = 0, lastFocus = null;

    // With script, the search form gives way to the palette's button. Done here, and only here: if this script does not load,
    // the form stays and the search still works.
    document.querySelectorAll("[data-palette-fallback]").forEach(function (form) { form.hidden = true; });
    document.querySelectorAll("[data-palette-open]").forEach(function (button) { button.hidden = false; });
    // On a Mac the shortcut is Cmd K.
    if (/Mac|iPhone|iPad/.test(navigator.platform || "")) {
        document.querySelectorAll(".ged-search-trigger .ged-kbd").forEach(function (k) { k.textContent = "\u2318 K"; });
    }
    var status = dialog.querySelector(".ged-palette__status");

    // Accents and case do not matter: "procedure" finds "Procédures".
    function fold(text) { return text.normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase(); }

    function pages() {
        var found = [];
        document.querySelectorAll("#gedSidebar .ged-nav-link").forEach(function (link) {
            var label = link.querySelector(".ged-nav-label");
            var icon = link.querySelector("i");
            if (!label) return;
            found.push({ label: label.textContent.trim(), icon: icon ? icon.className : "bi bi-file-earmark", href: link.getAttribute("href") });
        });
        found.push({ label: "Mon profil", icon: "bi bi-person", href: dialog.dataset.profileUrl });
        found.push({ label: "Notifications", icon: "bi bi-bell", href: dialog.dataset.notificationsUrl });
        return found;
    }

    function actions() {
        var found = [];
        if (window.gedTheme) found.push({ label: "Basculer le thème clair / sombre", icon: "bi bi-circle-half", run: function () { window.gedTheme.toggle(); } });
        var logout = document.querySelector("[data-logout-form]");
        if (logout) found.push({ label: "Se déconnecter", icon: "bi bi-box-arrow-right", run: function () { logout.requestSubmit ? logout.requestSubmit() : logout.submit(); } });
        return found;
    }

    // The label with the matched part in <mark>, built from text nodes.
    function labelled(text, query) {
        var span = document.createElement("span");
        span.className = "ged-palette__label";
        var at = query ? fold(text).indexOf(fold(query)) : -1;
        if (at < 0) { span.textContent = text; return span; }
        span.appendChild(document.createTextNode(text.slice(0, at)));
        var mark = document.createElement("mark");
        mark.textContent = text.slice(at, at + query.length);
        span.appendChild(mark);
        span.appendChild(document.createTextNode(text.slice(at + query.length)));
        return span;
    }

    function section(title) {
        var heading = document.createElement("div");
        heading.className = "ged-palette__section";
        heading.setAttribute("role", "presentation");
        heading.textContent = title;
        list.appendChild(heading);
    }

    function option(item, query) {
        var index = items.length;
        items.push(item);
        var row = document.createElement("div");
        row.className = "ged-palette__item";
        row.id = "gedPaletteItem" + index;
        row.setAttribute("role", "option");
        row.dataset.index = String(index);
        var icon = document.createElement("i");
        icon.className = item.icon;
        icon.setAttribute("aria-hidden", "true");
        row.appendChild(icon);
        row.appendChild(labelled(item.label, item.plain ? "" : query));
        var go = document.createElement("i");
        go.className = "bi bi-arrow-right ged-palette__go";
        go.setAttribute("aria-hidden", "true");
        row.appendChild(go);
        list.appendChild(row);
    }

    function draw() {
        var query = input.value.trim(), folded = fold(query);
        var matches = function (item) { return !folded || fold(item.label).indexOf(folded) >= 0; };
        items = [];
        list.textContent = "";

        if (query) {
            section("Documents");
            option({ label: "Rechercher « " + query + " » dans les documents", plain: true, icon: "bi bi-search",
                     href: dialog.dataset.searchUrl + "?MotCle=" + encodeURIComponent(query) }, query);
        }
        var foundPages = pages().filter(matches);
        if (foundPages.length) { section("Pages"); foundPages.forEach(function (p) { option(p, query); }); }
        var foundActions = actions().filter(matches);
        if (foundActions.length) { section("Actions"); foundActions.forEach(function (a) { option(a, query); }); }

        if (!items.length) {
            var empty = document.createElement("div");
            empty.className = "ged-palette__empty";
            empty.textContent = "Aucun résultat";
            list.appendChild(empty);
        }
        if (status) status.textContent = items.length ? items.length + (items.length > 1 ? " résultats" : " résultat") : "Aucun résultat";
        select(Math.min(selected, Math.max(items.length - 1, 0)));
    }

    // Enter goes to a page or an action whose name matches what was typed; with none, to the document search.
    function preferred() { return input.value.trim() && items.length > 1 ? 1 : 0; }

    function select(index) {
        selected = index;
        list.querySelectorAll(".ged-palette__item").forEach(function (row) {
            var on = Number(row.dataset.index) === index;
            row.classList.toggle("is-selected", on);
            row.setAttribute("aria-selected", on ? "true" : "false");
            if (on) { input.setAttribute("aria-activedescendant", row.id); row.scrollIntoView({ block: "nearest" }); }
        });
        if (!items.length) input.removeAttribute("aria-activedescendant");
    }

    function run(index) {
        var item = items[index];
        if (!item) return;
        close();
        if (item.href) window.location.assign(item.href);
        else if (item.run) item.run();
    }

    function open() {
        if (dialog.open) return;
        lastFocus = document.activeElement;
        input.value = "";
        selected = 0;
        draw();
        dialog.showModal();
        input.focus();
    }

    function close() { if (dialog.open) dialog.close(); }

    dialog.addEventListener("close", function () { if (lastFocus && lastFocus.focus) lastFocus.focus(); });
    // A click on the backdrop (outside the box) closes.
    dialog.addEventListener("click", function (e) { if (e.target === dialog) close(); });

    input.addEventListener("input", function () { selected = 0; draw(); select(preferred()); });
    input.addEventListener("keydown", function (e) {
        if (e.key === "ArrowDown") { e.preventDefault(); if (items.length) select((selected + 1) % items.length); }
        else if (e.key === "ArrowUp") { e.preventDefault(); if (items.length) select((selected - 1 + items.length) % items.length); }
        else if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); run(selected); }
    });
    list.addEventListener("mousemove", function (e) {
        var row = e.target.closest(".ged-palette__item");
        if (row && Number(row.dataset.index) !== selected) select(Number(row.dataset.index));
    });
    list.addEventListener("click", function (e) {
        var row = e.target.closest(".ged-palette__item");
        if (row) run(Number(row.dataset.index));
    });

    document.addEventListener("click", function (e) {
        if (e.target.closest && e.target.closest("[data-palette-open]")) open();
    });
    document.addEventListener("keydown", function (e) {
        if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key && e.key.toLowerCase() === "k") { e.preventDefault(); dialog.open ? close() : open(); }
    });
})();
