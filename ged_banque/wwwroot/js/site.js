// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your JavaScript code.

// ─── Filtrage dynamique et réactif des pages de recherche ───
// Chaque formulaire portant l'attribut data-auto-filter relance automatiquement
// la recherche pendant la saisie (sans attendre le clic sur « Rechercher ») et
// met à jour uniquement la zone de résultats désignée par data-results-target.
(function () {
    function initFiltrageDynamique(form) {
        var cibleSelecteur = form.getAttribute("data-results-target");
        if (!cibleSelecteur) return;

        var minuteur = null;
        var derniereRequete = 0;

        function lancerRecherche() {
            var cible = document.querySelector(cibleSelecteur);
            if (!cible) return;

            var parametres = new URLSearchParams(new FormData(form)).toString();
            var base = form.getAttribute("action") || window.location.pathname;
            var url = base + (base.indexOf("?") >= 0 ? "&" : "?") + parametres;

            var jetonRequete = ++derniereRequete;
            cible.classList.add("ged-filtrage-encours");
            cible.setAttribute("aria-busy", "true");

            fetch(url, { headers: { "X-Requested-With": "XMLHttpRequest" } })
                .then(function (r) {
                    // A forced password change (or an expired session) answers 401/403: reload to land on the right page.
                    if (r.status === 401 || r.status === 403) { window.location.reload(); return Promise.reject("reload"); }
                    return r.text();
                })
                .then(function (html) {
                    // On ignore les réponses obsolètes (une saisie plus récente a eu lieu).
                    if (jetonRequete !== derniereRequete) return;

                    var docHtml = new DOMParser().parseFromString(html, "text/html");
                    var nouvelleCible = docHtml.querySelector(cibleSelecteur);
                    if (nouvelleCible) {
                        cible.innerHTML = nouvelleCible.innerHTML;
                    }
                    try { history.replaceState(null, "", url); } catch (e) { }
                })
                .catch(function () { /* silencieux : le bouton reste disponible en secours */ })
                .then(function () {
                    if (jetonRequete === derniereRequete) {
                        cible.classList.remove("ged-filtrage-encours");
                        cible.removeAttribute("aria-busy");
                    }
                });
        }

        function planifier(delai) {
            clearTimeout(minuteur);
            minuteur = setTimeout(lancerRecherche, delai);
        }

        // Saisie de texte : léger délai (debounce) pour ne pas surcharger le serveur.
        form.addEventListener("input", function () { planifier(350); });
        // Listes déroulantes / dates : réaction quasi immédiate.
        form.addEventListener("change", function () { planifier(120); });

        // Le bouton « Rechercher » reste fonctionnel : en interceptant l'envoi,
        // on effectue la recherche sans recharger toute la page.
        form.addEventListener("submit", function (e) {
            // Exception : un bouton d'envoi qui vise une AUTRE action (export vers Excel)
            // doit partir normalement, en emportant les filtres tels qu'ils sont saisis à
            // cet instant. Sans cette exception, l'export recevrait les critères du
            // chargement de la page au lieu de ceux affichés à l'écran.
            var declencheur = e.submitter || document.activeElement;
            if (declencheur && declencheur.hasAttribute && declencheur.hasAttribute("formaction")) {
                return;
            }

            e.preventDefault();
            clearTimeout(minuteur);
            lancerRecherche();
        });
    }

    document.addEventListener("DOMContentLoaded", function () {
        document.querySelectorAll("form[data-auto-filter]").forEach(initFiltrageDynamique);
    });
})();

// ─── Notifications globales (toasts temporaires) ───
// Gère l'apparition en douceur, la disparition automatique après un délai
// raisonnable et la fermeture manuelle immédiate. Le même comportement est
// appliqué à toutes les notifications de l'application, qu'elles proviennent
// du serveur (TempData) ou soient créées dynamiquement via window.gedNotify().
(function () {
    // Durée d'affichage avant disparition automatique (ms).
    var DUREE_AFFICHAGE = 3000; // 3 secondes avant la disparition automatique.
    var DUREE_SORTIE = 400; // doit rester >= à la transition CSS de sortie.

    var icones = {
        succes: "bi-check-circle-fill",
        info: "bi-info-circle-fill",
        avertissement: "bi-exclamation-triangle-fill",
        erreur: "bi-x-octagon-fill"
    };

    function obtenirConteneur() {
        var conteneur = document.getElementById("gedToasts");
        if (!conteneur) {
            conteneur = document.createElement("div");
            conteneur.id = "gedToasts";
            conteneur.className = "ged-toasts";
            conteneur.setAttribute("aria-live", "polite");
            conteneur.setAttribute("aria-atomic", "true");
            document.body.appendChild(conteneur);
        }
        return conteneur;
    }

    function fermer(toast) {
        if (!toast || toast.dataset.gedFerme === "1") return;
        toast.dataset.gedFerme = "1";
        clearTimeout(toast._gedMinuteur);
        toast.classList.remove("ged-toast--show");
        toast.classList.add("ged-toast--hide");
        setTimeout(function () {
            if (toast.parentNode) toast.parentNode.removeChild(toast);
        }, DUREE_SORTIE);
    }

    function planifierFermeture(toast) {
        // Durée d'affichage fixe : 3 secondes avant la disparition automatique.
        toast._gedMinuteur = setTimeout(function () { fermer(toast); }, DUREE_AFFICHAGE);
    }

    function activer(toast) {
        var bouton = toast.querySelector(".ged-toast__close");
        if (bouton) {
            bouton.addEventListener("click", function () { fermer(toast); });
        }

        // On suspend la disparition automatique tant que la souris survole le toast.
        toast.addEventListener("mouseenter", function () {
            clearTimeout(toast._gedMinuteur);
        });
        toast.addEventListener("mouseleave", function () {
            planifierFermeture(toast);
        });

        // Animation d'entrée douce, puis programmation de la sortie automatique.
        requestAnimationFrame(function () {
            requestAnimationFrame(function () { toast.classList.add("ged-toast--show"); });
        });
        planifierFermeture(toast);
    }

    // API publique : window.gedNotify("message", "succes"|"info"|"avertissement"|"erreur")
    window.gedNotify = function (message, type) {
        if (!message) return;
        type = icones[type] ? type : "info";
        var conteneur = obtenirConteneur();

        var toast = document.createElement("div");
        toast.className = "ged-toast ged-toast--" + type;
        toast.setAttribute("role", "status");
        toast.innerHTML =
            '<i class="ged-toast__icon bi ' + icones[type] + '"></i>' +
            '<span class="ged-toast__msg"></span>' +
            '<button type="button" class="ged-toast__close" aria-label="Fermer">&times;</button>';
        toast.querySelector(".ged-toast__msg").textContent = message;

        conteneur.appendChild(toast);
        activer(toast);
        return toast;
    };

    document.addEventListener("DOMContentLoaded", function () {
        // Active les toasts déjà rendus côté serveur (issus de TempData).
        document.querySelectorAll("#gedToasts .ged-toast").forEach(activer);
    });
})();

// ─── Comportements déclarés par attributs data-* (aucun script ni gestionnaire en ligne : voir la CSP) ───
// data-confirm="message"        : demande une confirmation avant d'envoyer le formulaire ou de suivre le bouton/lien.
// data-print                    : ouvre la boîte d'impression du navigateur.
// data-toggle-sidebar="id"      : ouvre/ferme la barre latérale (classe « open »).
(function () {
    document.addEventListener("submit", function (e) {
        var form = e.target;
        var message = form.getAttribute && form.getAttribute("data-confirm");
        if (message && !window.confirm(message)) e.preventDefault();
    });

    document.addEventListener("click", function (e) {
        var element = e.target.closest ? e.target.closest("[data-confirm], [data-print], [data-toggle-sidebar]") : null;
        if (!element) return;

        if (element.hasAttribute("data-print")) {
            e.preventDefault();
            window.print();
            return;
        }

        if (element.hasAttribute("data-toggle-sidebar")) {
            var cible = document.getElementById(element.getAttribute("data-toggle-sidebar"));
            if (cible) cible.classList.toggle("open");
            return;
        }

        // A form carries its data-confirm on the submit event (above); a button or a link carries it on the click.
        if (element.tagName !== "FORM" && !window.confirm(element.getAttribute("data-confirm"))) e.preventDefault();
    });
})();

// ─── Taille maximale d'un fichier téléversé (data-max-bytes) ───
// Le serveur refuse de toute façon au-delà de la limite ; ce contrôle évite d'envoyer 100 Mo pour recevoir une page d'erreur.
(function () {
    function trop(input) {
        var max = parseInt(input.getAttribute("data-max-bytes"), 10);
        return max > 0 && input.files && input.files.length > 0 && input.files[0].size > max;
    }

    function refuser(input) {
        var mo = Math.round(parseInt(input.getAttribute("data-max-bytes"), 10) / 1048576);
        window.alert("Ce fichier dépasse la taille maximale autorisée (" + mo + " Mo). Réduisez-le ou découpez-le, puis recommencez.");
        input.value = "";
    }

    document.addEventListener("change", function (e) {
        var input = e.target;
        if (input.matches && input.matches('input[type="file"][data-max-bytes]') && trop(input)) refuser(input);
    });

    document.addEventListener("submit", function (e) {
        var inputs = e.target.querySelectorAll ? e.target.querySelectorAll('input[type="file"][data-max-bytes]') : [];
        for (var i = 0; i < inputs.length; i++) {
            if (trop(inputs[i])) { e.preventDefault(); refuser(inputs[i]); return; }
        }
    });
})();

// ─── Un seul envoi (data-submit-once) ───
// Un téléversement de 100 Mo ne doit pas partir deux fois sur un double clic : après le premier envoi valide, les boutons du formulaire
// sont désactivés. Le formulaire déjà parti n'est pas touché (désactivation après l'événement), et un formulaire refusé par la
// validation du navigateur (événement annulé) garde ses boutons.
(function () {
    document.addEventListener("submit", function (e) {
        var form = e.target;
        if (!form.hasAttribute || !form.hasAttribute("data-submit-once")) return;

        window.setTimeout(function () {
            if (e.defaultPrevented) return;
            var boutons = form.querySelectorAll('button[type="submit"], input[type="submit"]');
            for (var i = 0; i < boutons.length; i++) {
                boutons[i].disabled = true;
                if (boutons[i].tagName === "BUTTON") boutons[i].textContent = "Envoi en cours…";
            }
        }, 0);
    });
})();


// ─── Message qui disparaît seul (data-auto-dismiss="secondes") ───
// Un élément portant cet attribut s'efface en fondu puis est retiré de la page après le nombre de secondes indiqué. Sans animation
// (préférence « réduire les animations »), il est retiré tout de suite.
(function () {
    var DUREE_FONDU = 400;

    function retirer(element) {
        if (element.parentNode) element.parentNode.removeChild(element);
    }

    document.querySelectorAll("[data-auto-dismiss]").forEach(function (element) {
        var secondes = parseFloat(element.getAttribute("data-auto-dismiss"));
        if (!(secondes > 0)) return;

        window.setTimeout(function () {
            var sansAnimation = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
            if (sansAnimation) { retirer(element); return; }
            element.classList.add("ged-dismissing");
            window.setTimeout(function () { retirer(element); }, DUREE_FONDU);
        }, secondes * 1000);
    });
})();
