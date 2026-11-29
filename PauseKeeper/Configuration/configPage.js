define(['loading'], function (loading) {
    'use strict';
    var pluginId = '6f3c2a8e-5d41-4b7a-9e2c-8a1f0d4b7c35';

    return function (view) {
        var form = view.querySelector('.pauseKeeperConfigForm');

        var timer = null;
        function esc(t) { return String(t == null ? '' : t).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }
        function time(iso) { return iso ? new Date(iso).toLocaleTimeString() : '—'; }
        function dateTime(iso) { return iso ? new Date(iso).toLocaleString() : '—'; }
        function refreshStatus() {
            ApiClient.getJSON(ApiClient.getUrl('PauseKeeper/Status')).then(function (s) {
                var line = view.querySelector('#pkStatusLine');
                if (!s.Running) {
                    line.innerHTML = '<span style="color:#e53935;">&#9679;</span> <b>Not running</b> — Emby did not start the background service. Restart the server.';
                } else if (!s.Enabled) {
                    line.innerHTML = '<span style="color:#fb8c00;">&#9679;</span> <b>Disabled</b> — running since ' + esc(dateTime(s.StartedUtc)) + ', but not keeping sessions alive.';
                } else {
                    line.innerHTML = '<span style="color:#43a047;">&#9679;</span> <b>Running</b> since ' + esc(dateTime(s.StartedUtc));
                }
                view.querySelector('#pkStatusStats').textContent = s.Running
                    ? (s.SessionsKeptAlive + ' paused session(s) kept alive · ' + s.TotalPings + ' keep-alive(s) · last ' + time(s.LastPingUtc)
                       + ' · ' + s.PlayersStopped + ' player(s) stopped' + (s.LastStopUtc ? ' (last ' + time(s.LastStopUtc) + ')' : ''))
                    : '';
                var list = s.Paused || [];
                view.querySelector('#pkPausedList').innerHTML = list.length
                    ? '<b>Paused now:</b><br/>' + list.map(function (p) {
                        return esc(p.User || 'Someone') + ' · ' + esc(p.Item || 'something') + ' · ' + esc(p.Device || '') + ' (' + esc(p.Client || '') + ') · paused ' + esc(p.PausedMinutes) + ' min · ' + esc(p.Pings) + ' keep-alive(s)';
                    }).join('<br/>')
                    : 'Nothing paused right now.';
            }, function () {
                view.querySelector('#pkStatusLine').innerHTML = '<span style="color:#e53935;">&#9679;</span> <b>Status unavailable</b> — the plugin service did not answer.';
            });
        }

        view.addEventListener('viewhide', function () { if (timer) { clearInterval(timer); timer = null; } });

        view.addEventListener('viewshow', function () {
            refreshStatus();
            if (timer) clearInterval(timer);
            timer = setInterval(refreshStatus, 5000);
            loading.show();
            ApiClient.getPluginConfiguration(pluginId).then(function (c) {
                view.querySelector('#pkEnabled').checked = c.Enabled !== false;
                view.querySelector('#pkMaxPauseMinutes').value = (c.MaxPauseMinutes == null ? 120 : c.MaxPauseMinutes);
                view.querySelector('#pkVerbose').checked = !!c.VerboseLogging;
                view.querySelector('#pkStopAtMax').checked = c.StopPlayerAtMax !== false;
                view.querySelector('#pkShowMsg').checked = c.ShowStopMessage !== false;
                view.querySelector('#pkMsg').value = c.StopMessage || 'Playback stopped after a long pause.';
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
                c.StopPlayerAtMax = view.querySelector('#pkStopAtMax').checked;
                c.ShowStopMessage = view.querySelector('#pkShowMsg').checked;
                c.StopMessage = view.querySelector('#pkMsg').value || 'Playback stopped after a long pause.';
                ApiClient.updatePluginConfiguration(pluginId, c).then(function (r) {
                    Dashboard.processPluginConfigurationUpdateResult(r);
                });
            });
            return false;
        });
    };
});
