// Behaviour of the compose window (markup: Views/Shared/_AnnouncementCompose.cshtml), on the page reached after a publication
// and on the document sheet: minimise to the title bar, enlarge, close (sheet only), recipients field that grows with its content.
(function () {
    "use strict";

    var panel = document.getElementById("ged-compose");
    if (!panel) return;

    var recipients = document.getElementById("Recipients");

    function grow() {
        if (!recipients) return;
        recipients.style.height = "auto";
        recipients.style.height = Math.min(recipients.scrollHeight, 120) + "px";
    }

    function open(event) {
        // The button is a link to the dedicated page (that is what works without JavaScript): here the panel opens over the page.
        if (event && event.preventDefault) event.preventDefault();
        panel.hidden = false;
        panel.classList.remove("is-minimized");
        grow();
        if (recipients) recipients.focus();
    }

    function close() {
        panel.hidden = true;
        // Back to the button that opened it, so the keyboard user does not lose their place.
        var opener = document.querySelector("[data-compose-open]");
        if (opener) opener.focus();
    }

    var minimise = panel.querySelector("[data-compose-minimize]");
    var enlarge = panel.querySelector("[data-compose-expand]");

    if (minimise) {
        minimise.addEventListener("click", function () {
            var minimised = panel.classList.toggle("is-minimized");
            minimise.setAttribute("title", minimised ? "Rétablir" : "Réduire");
            minimise.setAttribute("aria-label", minimised ? "Rétablir" : "Réduire");
            if (!minimised && recipients) recipients.focus();
        });
    }

    if (enlarge) {
        enlarge.addEventListener("click", function () {
            panel.classList.remove("is-minimized");
            var enlarged = panel.classList.toggle("is-expanded");
            enlarge.setAttribute("title", enlarged ? "Réduire la taille" : "Agrandir");
            enlarge.setAttribute("aria-label", enlarged ? "Réduire la taille" : "Agrandir");
            var icon = enlarge.querySelector("i");
            if (icon) icon.className = enlarged ? "bi bi-arrows-angle-contract" : "bi bi-arrows-angle-expand";
            grow();
        });
    }

    Array.prototype.forEach.call(document.querySelectorAll("[data-compose-open]"), function (button) {
        button.addEventListener("click", open);
    });

    Array.prototype.forEach.call(panel.querySelectorAll("[data-compose-close]"), function (button) {
        button.addEventListener("click", close);
    });

    // Escape closes the panel opened over the fiche.
    document.addEventListener("keydown", function (event) {
        if (event.key === "Escape" && !panel.hidden && panel.querySelector("[data-compose-close]")) close();
    });

    // The confirmation is asked AFTER the validation (a form with an error is not sent, so nothing is asked) and says how many people
    // will receive the message. Capture phase on the form: it runs before the "submit once" script, which then sees a cancelled send.
    var form = panel.querySelector("form");
    if (form && recipients) {
        form.addEventListener("submit", function (event) {
            var jq = window.jQuery;
            if (jq && jq.fn && jq.fn.valid && !jq(form).valid()) return; // the validation shows its messages and stops the send

            var count = (recipients.value || "").split(/[\s,;]+/).filter(function (token) { return token.indexOf("@") > 0; }).length;
            var question = "Envoyer à " + count + " destinataire(s) ? Une version ne peut être notifiée qu'une seule fois.";
            if (!window.confirm(question)) {
                event.preventDefault();
                event.stopImmediatePropagation();
            }
        }, true);
    }

    if (recipients) {
        recipients.addEventListener("input", grow);
        if (!panel.hidden) {
            grow();
            // The recipients come first, as in a mail client; a form sent back with errors starts at its first problem.
            var firstError = panel.querySelector(".input-validation-error");
            (firstError || recipients).focus();
        }
    }
})();
