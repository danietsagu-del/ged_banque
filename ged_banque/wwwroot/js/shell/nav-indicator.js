// The sidebar's sliding marker: one gold marker moves to the active link. On a new page it starts where the previous page left
// it (sessionStorage) and springs to the new link; it follows a folder that opens or closes. Without this script the active link
// keeps its own mark (CSS: .ged-nav:not(.has-indicator)).
(function () {
    var nav = document.querySelector(".ged-nav");
    var marker = nav && nav.querySelector(".ged-nav-indicator");
    if (!nav || !marker) return;
    var KEY = "ged-nav-top";

    function remembered() {
        try { var v = parseFloat(sessionStorage.getItem(KEY)); return isNaN(v) ? null : v; } catch (e) { return null; }
    }
    function remember(top) { try { sessionStorage.setItem(KEY, String(top)); } catch (e) { /* not remembered */ } }

    // The active link whose folder is open (a link inside a closed folder is not visible: no marker).
    function activeLink() {
        var link = nav.querySelector(".ged-nav-link.active");
        return link && link.offsetParent !== null && link.getClientRects().length > 0 ? link : null;
    }

    function jump(top) {
        marker.style.transition = "none";
        marker.style.transform = "translateY(" + top + "px)";
        marker.getBoundingClientRect(); // commits the position before the transition comes back
        marker.style.transition = "";
    }

    function place(animate) {
        var link = activeLink();
        if (!link) { marker.style.opacity = "0"; return; }
        var top = link.getBoundingClientRect().top - nav.getBoundingClientRect().top + nav.scrollTop;
        if (!animate) jump(top);
        marker.style.height = link.offsetHeight + "px";
        marker.style.transform = "translateY(" + top + "px)";
        marker.style.opacity = "1";
        remember(top);
    }

    nav.classList.add("has-indicator");
    var from = remembered();
    if (from !== null && activeLink()) { jump(from); marker.style.opacity = "1"; }
    requestAnimationFrame(function () { place(from !== null); });

    // A folder that opens or closes moves the links below it: the marker follows them frame by frame during Bootstrap's
    // collapse animation, then settles at its end.
    var following = 0;
    function follow() { place(false); following = requestAnimationFrame(follow); }
    function startFollowing() { cancelAnimationFrame(following); following = requestAnimationFrame(follow); }
    function stopFollowing() { cancelAnimationFrame(following); following = 0; place(false); }
    nav.addEventListener("show.bs.collapse", startFollowing);
    nav.addEventListener("hide.bs.collapse", startFollowing);
    nav.addEventListener("shown.bs.collapse", stopFollowing);
    nav.addEventListener("hidden.bs.collapse", stopFollowing);
    window.addEventListener("resize", function () { place(false); });
})();
