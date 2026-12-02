// Charts of the supervision page. The numbers come from a JSON data block written by the page (never from inline code).
// The colours are the design tokens, read again when the theme changes; sizes are written in French units.
(function () {
    var holder = document.getElementById('donneesSupervision');
    if (!holder || typeof Chart === 'undefined') return;
    var d = JSON.parse(holder.textContent);
    var root = document.documentElement;
    var reduced = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

    function token(name) { return getComputedStyle(root).getPropertyValue(name).trim(); }
    // The same units and rounding as the server's SupervisionViewModel.FormaterTaille, so tiles and tooltips agree.
    function size(bytes) {
        var units = ['o', 'Ko', 'Mo', 'Go', 'To'], i = 0, v = Number(bytes) || 0;
        while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
        return v.toLocaleString('fr-FR', { maximumFractionDigits: 2, useGrouping: false }) + ' ' + units[i];
    }
    function palette() {
        return {
            gold: token('--gold'), goldSoft: token('--gold-soft'), line: token('--line'), free: token('--line-2'),
            ink2: token('--ink-2'), font: token('--font')
        };
    }

    var charts = [], first = true;
    function draw() {
        charts.forEach(function (c) { c.destroy(); });
        charts = [];
        var p = palette();
        Chart.defaults.color = p.ink2;
        if (p.font) Chart.defaults.font.family = p.font;
        // Only the first drawing grows in; a theme change redraws in place.
        var animation = reduced || !first ? false : { duration: 700 };
        first = false;

        charts.push(new Chart(document.getElementById('graphiqueRepartition'), {
            type: 'doughnut',
            data: {
                labels: ['Espace utilisé', 'Espace libre'],
                datasets: [{ data: [d.used, d.free], backgroundColor: [p.gold, p.free], borderWidth: 0 }]
            },
            options: {
                maintainAspectRatio: false, cutout: '68%', animation: animation,
                plugins: {
                    legend: { position: 'bottom', labels: { usePointStyle: true, boxWidth: 8 } },
                    tooltip: { callbacks: { label: function (c) { return ' ' + c.label + ' : ' + size(c.raw); } } }
                }
            }
        }));

        var canvas = document.getElementById('graphiqueEvolution');
        if (canvas && d.labels.length > 0) {
            charts.push(new Chart(canvas, {
                type: 'line',
                data: {
                    labels: d.labels,
                    datasets: [{
                        label: 'Taille cumulée des documents',
                        data: d.values,
                        borderColor: p.gold,
                        backgroundColor: p.goldSoft,
                        pointRadius: 0, pointHoverRadius: 4, borderWidth: 2,
                        fill: true,
                        tension: 0.3
                    }]
                },
                options: {
                    maintainAspectRatio: false, animation: animation,
                    interaction: { mode: 'index', intersect: false },
                    plugins: {
                        legend: { display: false },
                        tooltip: { callbacks: { label: function (c) { return ' ' + size(c.raw); } } }
                    },
                    scales: {
                        x: { grid: { display: false }, ticks: { maxTicksLimit: 8 } },
                        y: { beginAtZero: true, grid: { color: p.line }, border: { display: false }, ticks: { callback: function (v) { return size(v); } } }
                    }
                }
            }));
        }
    }

    draw();
    // The theme switch sets data-theme on <html>: redraw with the other theme's tokens.
    new MutationObserver(function () { draw(); }).observe(root, { attributes: true, attributeFilter: ['data-theme'] });
})();
