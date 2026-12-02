// Opens the "inform by e-mail" pop-up that follows a publication (markup: Views/Shared/_AnnouncementInvitation.cshtml).
(function () {
    "use strict";

    function show() {
        var element = document.getElementById("annonce-invitation");
        if (element && window.bootstrap && window.bootstrap.Modal) {
            window.bootstrap.Modal.getOrCreateInstance(element).show();
        }
    }

    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", show);
    else show();
})();
