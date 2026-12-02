(function () {
    var formulaire = document.getElementById("formSelectionArchivage");
    var bascule = document.getElementById("basculeSelectionArchivage");
    var barre = document.getElementById("barreSelectionArchivage");
    var compteur = document.getElementById("compteurSelection");
    var boutonArchiver = document.getElementById("boutonArchiverSelection");
    var annuler = document.getElementById("annulerSelectionArchivage");
    var zone = document.getElementById("zoneResultats");
    if (!formulaire || !bascule) return;

    function casesDocuments() {
        return formulaire.querySelectorAll(".ged-case-document");
    }

    function actualiser() {
        var cochees = formulaire.querySelectorAll(".ged-case-document:checked").length;
        var total = casesDocuments().length;
        compteur.textContent = cochees;
        boutonArchiver.disabled = cochees === 0;

        var cocherTout = document.getElementById("cocherTout");
        if (cocherTout) {
            cocherTout.checked = total > 0 && cochees === total;
            cocherTout.indeterminate = cochees > 0 && cochees < total;
        }
    }

    function relancerRecherche() {
        var recherche = document.getElementById("formRechercheDocuments");
        if (recherche) recherche.dispatchEvent(new Event("change", { bubbles: true }));
    }

    function definirMode(actif) {
        formulaire.classList.toggle("ged-selection-active", actif);
        barre.hidden = !actif;

        // The list shows the documents online only: every row can be selected, no filter to impose.
        if (!actif) casesDocuments().forEach(function (c) { c.checked = false; });

        relancerRecherche();
        actualiser();
    }

    bascule.addEventListener("click", function () {
        definirMode(!formulaire.classList.contains("ged-selection-active"));
    });

    annuler.addEventListener("click", function () { definirMode(false); });

    // Délégation : les lignes sont recréées à chaque recherche, l'écouteur posé
    // sur le formulaire continue donc de fonctionner sans être réinstallé.
    formulaire.addEventListener("change", function (e) {
        if (e.target.id === "cocherTout") {
            var etat = e.target.checked;
            casesDocuments().forEach(function (c) { c.checked = etat; });
        }
        actualiser();
    });

    // Après un rafraîchissement de la liste, les nouvelles lignes arrivent
    // décochées : on remet le compteur à jour.
    if (zone && window.MutationObserver) {
        new MutationObserver(actualiser).observe(zone, { childList: true, subtree: true });
    }

    actualiser();
})();
