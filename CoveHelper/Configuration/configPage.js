define(['loading'], function (loading) {
    'use strict';
    var pluginId = '4918235a-c0e2-445d-9b1d-8d8e8b9d472d';

    return function (view) {
        var form = view.querySelector('.coveHelperConfigForm');

        var timer = null;
        function esc(t) { return String(t == null ? '' : t).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }
        function time(iso) { return iso ? new Date(iso).toLocaleTimeString() : '—'; }
        function dateTime(iso) { return iso ? new Date(iso).toLocaleString() : '—'; }
        function renderUpdate(u) {
            if (!u) return;
            var line = view.querySelector('#chUpdateLine');
            var res = u.LastResult || '';
            var color = /^(Error|Signature)/.test(res) ? '#e53935' : (u.PendingVersion ? '#fb8c00' : '#43a047');
            line.innerHTML = '<span style="color:' + color + ';">&#9679;</span> Installed <b>v' + esc(u.InstalledVersion) + '</b> · ' + esc(u.Checking ? 'Checking…' : res);
            view.querySelector('#chUpdateInfo').textContent = 'Latest seen: ' + (u.LatestSeenVersion ? 'v' + u.LatestSeenVersion : '—')
                + ' · channel: ' + (u.BetaUpdates ? 'beta' : 'official') + ' · last check ' + dateTime(u.LastCheckUtc)
                + (u.RestartPending ? ' · Emby restart required' + (u.AutoRestart && u.CanSelfRestart ? ' (automatic when nobody is playing)' : '') : '');
        }
        function refreshStatus() {
            ApiClient.getJSON(ApiClient.getUrl('CoveHelper/Status')).then(function (all) {
                renderUpdate(all.Update);
                var rk = all.ResumeKeeper || {};
                view.querySelector('#rkStatusLine').innerHTML = !rk.Running
                    ? '<span style="color:#e53935;">&#9679;</span> <b>Not running</b> — restart the server.'
                    : (!rk.Enabled ? '<span style="color:#fb8c00;">&#9679;</span> <b>Off</b>'
                        : '<span style="color:#43a047;">&#9679;</span> <b>On</b>') + ' · ' + esc(rk.ResumePointsKept || 0) + ' resume point(s) kept'
                        + (rk.LastResumeKeptUtc ? ' · last ' + esc(dateTime(rk.LastResumeKeptUtc)) + (rk.LastItem ? ' (' + esc(rk.LastItem) + ')' : '') : '')
                        + (rk.LastSkippedReason ? '<br/>Last skipped: ' + esc(rk.LastSkippedItem || '?') + ' — ' + esc(rk.LastSkippedReason) + (rk.LastSkippedUtc ? ' (' + esc(dateTime(rk.LastSkippedUtc)) + ')' : '') : '')
                        + (rk.Error ? '<br/><span style="color:#e53935;">' + esc(rk.Error) + '</span>' : '');
                var sw = all.SubtitleWatcher || {};
                var swl = sw.LastSubtitleScan;
                view.querySelector('#swStatusLine').innerHTML = (!sw.Enabled ? '<span style="color:#fb8c00;">&#9679;</span> <b>Off</b>'
                        : (sw.Running ? '<span style="color:#43a047;">&#9679;</span> <b>Watching ' + esc(sw.Folders) + ' folder(s)</b>'
                            : '<span style="color:#e53935;">&#9679;</span> <b>Subtitle watcher: not available</b>' + (sw.Error ? '' : ' (starting, or no video library folders)')))
                    + ' · ' + esc(sw.Scans || 0) + ' item scan(s)'
                    + (swl ? ' · last ' + esc(dateTime(swl.Utc)) + ': ' + esc(swl.File) + ' → ' + esc(swl.Item) : '')
                    + (sw.Error ? '<br/><span style="color:#e53935;">Subtitle watcher: ' + esc(sw.Error) + '</span>' : '');
                var ni = all.NewItems || {};
                view.querySelector('#niStatusLine').innerHTML = (!ni.Running ? '<span style="color:#e53935;">&#9679;</span> <b>Not running</b> — restart the server.'
                        : (!ni.Enabled ? '<span style="color:#fb8c00;">&#9679;</span> <b>Off</b>' : '<span style="color:#43a047;">&#9679;</span> <b>On</b>'))
                    + ' · ' + esc(ni.Pending || 0) + ' waiting · ' + esc(ni.Sent || 0) + ' sent · ' + esc(ni.Deduplicated || 0) + ' duplicate(s) merged'
                    + (ni.LastSentUtc ? ' · last ' + esc(dateTime(ni.LastSentUtc)) + (ni.LastItem ? ' (' + esc(ni.LastItem) + ')' : '') : '')
                    + (ni.Error ? '<br/><span style="color:#e53935;">' + esc(ni.Error) + '</span>' : '');
                var mk = all.Markers || {};
                view.querySelector('#mkStatusLine').innerHTML = (!mk.Running ? '<span style="color:#e53935;">&#9679;</span> <b>Not running</b> — restart the server.'
                        : (!mk.Enabled ? '<span style="color:#fb8c00;">&#9679;</span> <b>Off</b>' : '<span style="color:#43a047;">&#9679;</span> <b>' + (mk.Busy ? 'Running now…' : 'On') + '</b>'))
                    + ' · ' + esc(mk.IntrosFilled || 0) + ' intro(s) and ' + esc(mk.CreditsFilled || 0) + ' credits marker(s) added'
                    + ' · last run ' + esc(dateTime(mk.LastRunUtc)) + (mk.LastRunUtc ? ' (' + esc(mk.LastRunItems || 0) + ' checked, +' + esc(mk.LastRunIntros || 0) + ' intro, +' + esc(mk.LastRunCredits || 0) + ' credits)' : '')
                    + (mk.Error ? '<br/><span style="color:#e53935;">' + esc(mk.Error) + '</span>' : '');
                var pi = all.PlaybackInsight || {};
                view.querySelector('#piStatusLine').innerHTML = (!pi.Enabled ? '<span style="color:#fb8c00;">&#9679;</span> <b>Off</b>' : '<span style="color:#43a047;">&#9679;</span> <b>On</b>')
                    + ' · ' + esc(pi.Requests || 0) + ' request(s)' + (pi.LastRequestUtc ? ' · last ' + esc(dateTime(pi.LastRequestUtc)) : '')
                    + ' · ' + esc(pi.ActiveTranscodes || 0) + ' transcode(s) now · hardware: ' + esc(pi.HardwareAcceleration || 'unknown')
                    + (pi.Error ? '<br/><span style="color:#e53935;">' + esc(pi.Error) + '</span>' : '');
                var ls = all.LibraryStats || {};
                view.querySelector('#lsStatusLine').innerHTML = (!ls.Enabled ? '<span style="color:#fb8c00;">&#9679;</span> <b>Off</b>'
                        : '<span style="color:#43a047;">&#9679;</span> <b>' + (ls.Running ? 'Computing now…' : 'On') + '</b>')
                    + ' · last computed ' + esc(dateTime(ls.ComputedUtc)) + (ls.ComputedUtc ? ' in ' + esc(ls.DurationSeconds) + ' s · ' + esc(ls.Items || 0) + ' titles' : '')
                    + (ls.PlaybackReportingAvailable === false ? ' · Playback Reporting not found (Insights need it)' : '')
                    + (ls.Error ? '<br/><span style="color:#e53935;">' + esc(ls.Error) + '</span>' : '');
                var s = all.PauseKeeper || {};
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

        view.querySelector('#chCheckNow').addEventListener('click', function () {
            view.querySelector('#chUpdateLine').textContent = 'Checking…';
            ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('CoveHelper/Update/Check'), dataType: 'json' }).then(renderUpdate, function () {
                view.querySelector('#chUpdateLine').textContent = 'Check failed — see the Emby log (CoveHelper:).';
            });
        });

        view.querySelector('#mkRun').addEventListener('click', function () {
            ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('CoveHelper/Markers/Run'), dataType: 'json' }).then(refreshStatus, refreshStatus);
        });
        view.querySelector('#lsRun').addEventListener('click', function () {
            ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('CoveHelper/Stats/Refresh'), dataType: 'json' }).then(refreshStatus, refreshStatus);
        });
        view.querySelector('#mkUndo').addEventListener('click', function () {
            if (!confirm('Remove every marker Cove Helper added and turn the Marker Filler off?')) return;
            ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('CoveHelper/Markers/Undo'), dataType: 'json' }).then(function (r) {
                alert((r.MarkersRemoved || 0) + ' marker(s) removed from ' + (r.ItemsChanged || 0) + ' item(s).' + (r.Error ? ' Error: ' + r.Error : ''));
                view.querySelector('#mkEnabled').checked = false;
                refreshStatus();
            });
        });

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
                view.querySelector('#chAutoUpdate').checked = c.AutoUpdate !== false;
                view.querySelector('#chAutoRestart').checked = c.AutoRestart !== false;
                view.querySelector('#chBeta').checked = !!c.BetaUpdates;
                view.querySelector('#rkEnabled').checked = c.KeepShortResume !== false;
                view.querySelector('#rkPlayed').checked = c.KeepResumeForPlayed !== false;
                view.querySelector('#rkMinSeconds').value = (c.MinResumeSeconds == null ? 60 : c.MinResumeSeconds);
                view.querySelector('#swEnabled').checked = c.WatchSubtitles !== false;
                view.querySelector('#niEnabled').checked = c.NotifyNewItems !== false;
                view.querySelector('#niDelay').value = (c.NotifyDelaySeconds == null ? 60 : c.NotifyDelaySeconds);
                view.querySelector('#mkEnabled').checked = c.FillMarkers !== false;
                view.querySelector('#mkSeason').checked = c.FillCreditsFromSeason !== false;
                view.querySelector('#piEnabled').checked = c.PlaybackInsight !== false;
                view.querySelector('#lsEnabled').checked = c.LibraryStats !== false;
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
                c.AutoUpdate = view.querySelector('#chAutoUpdate').checked;
                c.AutoRestart = view.querySelector('#chAutoRestart').checked;
                c.BetaUpdates = view.querySelector('#chBeta').checked;
                c.KeepShortResume = view.querySelector('#rkEnabled').checked;
                c.KeepResumeForPlayed = view.querySelector('#rkPlayed').checked;
                var ms = parseInt(view.querySelector('#rkMinSeconds').value, 10);
                c.MinResumeSeconds = isNaN(ms) || ms < 1 ? 60 : ms;
                c.WatchSubtitles = view.querySelector('#swEnabled').checked;
                c.NotifyNewItems = view.querySelector('#niEnabled').checked;
                var nd = parseInt(view.querySelector('#niDelay').value, 10);
                c.NotifyDelaySeconds = isNaN(nd) || nd < 5 ? 60 : Math.min(nd, 3600);
                c.FillMarkers = view.querySelector('#mkEnabled').checked;
                c.FillCreditsFromSeason = view.querySelector('#mkSeason').checked;
                c.PlaybackInsight = view.querySelector('#piEnabled').checked;
                c.LibraryStats = view.querySelector('#lsEnabled').checked;
                ApiClient.updatePluginConfiguration(pluginId, c).then(function (r) {
                    Dashboard.processPluginConfigurationUpdateResult(r);
                });
            });
            return false;
        });
    };
});
