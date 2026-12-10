(function () {
    document.querySelectorAll('.chart-visibility-toggle').forEach(function (button) {
        var card = document.getElementById(button.getAttribute('aria-controls'));
        button.addEventListener('click', function () {
            card.hidden = !card.hidden;
            button.setAttribute('aria-pressed', String(!card.hidden));
            if (!card.hidden && typeof Chart !== 'undefined') {
                var chart = Chart.getChart(card.querySelector('canvas'));
                if (chart) chart.resize();
            }
        });
    });
})();
