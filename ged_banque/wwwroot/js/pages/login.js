// Sign-in page: show / hide the password, the Caps Lock hint, and the busy state of the button while the form leaves.
(function () {
    var password = document.querySelector("[data-password]");
    var toggle = document.querySelector("[data-password-toggle]");
    var caps = document.getElementById("capsHint");
    var form = document.querySelector("[data-login-form]");

    // One fixed name ("Afficher le mot de passe"); the state is aria-pressed.
    if (password && toggle) {
        toggle.addEventListener("click", function () {
            var show = password.type === "password";
            password.type = show ? "text" : "password";
            toggle.setAttribute("aria-pressed", show ? "true" : "false");
            var icon = toggle.querySelector("i");
            if (icon) icon.className = show ? "bi bi-eye-slash" : "bi bi-eye";
            password.focus();
        });
    }

    // The hint describes the field only while it is shown (a hidden element named by aria-describedby is still read out).
    // Only the hint's own id is added or removed: the validation script keeps its error message in the same list.
    if (password && caps) {
        var showCaps = function (on) {
            caps.hidden = !on;
            var ids = (password.getAttribute("aria-describedby") || "").split(/\s+/).filter(function (id) { return id && id !== caps.id; });
            if (on) ids.push(caps.id);
            if (ids.length) password.setAttribute("aria-describedby", ids.join(" "));
            else password.removeAttribute("aria-describedby");
        };
        var check = function (e) { if (e.getModifierState) showCaps(e.getModifierState("CapsLock")); };
        password.addEventListener("keydown", check);
        password.addEventListener("keyup", check);
        password.addEventListener("blur", function () { showCaps(false); });
    }

    // Busy state once the submission really goes (the validation script may have stopped it). The button stays enabled: a
    // second submission is only ignored while busy, and the state ends by itself (a cancelled navigation, Esc, Stop).
    if (form) {
        var button = form.querySelector("[data-busy-label]");
        var label = button ? button.querySelector("span") : null;
        var idle = label ? label.textContent : "";
        var busy = false, timer = 0;
        var setBusy = function (on) {
            busy = on;
            if (!button) return;
            if (on) button.setAttribute("aria-busy", "true"); else button.removeAttribute("aria-busy");
            if (label) label.textContent = on ? button.getAttribute("data-busy-label") : idle;
        };
        form.addEventListener("submit", function (e) {
            if (busy) { e.preventDefault(); return; }
            setTimeout(function () {
                if (e.defaultPrevented) return;
                setBusy(true);
                clearTimeout(timer);
                timer = setTimeout(function () { setBusy(false); }, 10000);
            }, 0);
        });
        // Back to this page from the browser's cache: ready again.
        window.addEventListener("pageshow", function (e) { if (e.persisted) { clearTimeout(timer); setBusy(false); } });
    }
})();
