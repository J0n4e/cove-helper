define(['loading'], function (loading) {
    'use strict';
    var pluginId = '6f3c2a8e-5d41-4b7a-9e2c-8a1f0d4b7c35';

    return function (view) {
        var form = view.querySelector('.pauseKeeperConfigForm');

        view.addEventListener('viewshow', function () {
            loading.show();
            ApiClient.getPluginConfiguration(pluginId).then(function (c) {
                view.querySelector('#pkEnabled').checked = c.Enabled !== false;
                view.querySelector('#pkMaxPauseMinutes').value = (c.MaxPauseMinutes == null ? 120 : c.MaxPauseMinutes);
                view.querySelector('#pkVerbose').checked = !!c.VerboseLogging;
                loading.hide();
            });
        });

        form.addEventListener('submit', function (e) {
            e.preventDefault();
            loading.show();
            ApiClient.getPluginConfiguration(pluginId).then(function (c) {
                c.Enabled = view.querySelector('#pkEnabled').checked;
                var m = parseInt(view.querySelector('#pkMaxPauseMinutes').value, 10);
                c.MaxPauseMinutes = isNaN(m) || m < 0 ? 120 : m;
                c.VerboseLogging = view.querySelector('#pkVerbose').checked;
                ApiClient.updatePluginConfiguration(pluginId, c).then(function (r) {
                    Dashboard.processPluginConfigurationUpdateResult(r);
                });
            });
            return false;
        });
    };
});
