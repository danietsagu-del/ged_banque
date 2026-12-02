// Refusal of an access request: the "Refuser" button opens one pop-up (markup: Views/DemandesAcces/Index.cshtml) where the reason is
// typed. The cross and "Annuler" close it with nothing sent. The listener is on the document: the results zone is redrawn by the filter.
(function () {
    "use strict";

    document.addEventListener("click", function (event) {
        var button = event.target.closest ? event.target.closest("[data-refuse-url]") : null;
        var element = document.getElementById("refus-demande");
        if (!button || !element || !window.bootstrap || !window.bootstrap.Modal) return;

        document.getElementById("refus-demande-form").setAttribute("action", button.getAttribute("data-refuse-url"));
        document.getElementById("refus-demande-libelle").textContent = button.getAttribute("data-refuse-label") || "";
        document.getElementById("refus-demande-motif").value = "";
        window.bootstrap.Modal.getOrCreateInstance(element).show();
    });

    document.addEventListener("shown.bs.modal", function (event) {
        if (event.target && event.target.id === "refus-demande") document.getElementById("refus-demande-motif").focus();
    });

    // One send only: a second click while the request travels would try to refuse twice.
    var form = document.getElementById("refus-demande-form");
    if (form) form.addEventListener("submit", function () {
        var submit = form.querySelector("button[type=submit]");
        if (submit) submit.disabled = true;
    });
})();
