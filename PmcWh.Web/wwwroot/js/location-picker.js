(function () {
    function isArea(loc) {
        return !!loc.areaName;
    }

    function groupKey(loc) {
        return isArea(loc) ? 'area:' + loc.locationId : 'rack:' + loc.rackNo;
    }

    function buildGroups(locations) {
        var racks = {};
        var areas = [];
        locations.forEach(function (loc) {
            if (isArea(loc)) {
                areas.push({ key: groupKey(loc), area: loc, items: [loc] });
            } else {
                (racks[loc.rackNo] = racks[loc.rackNo] || { key: groupKey(loc), rackNo: loc.rackNo, items: [] }).items.push(loc);
            }
        });
        var rackGroups = Object.keys(racks).map(function (k) { return racks[k]; })
            .sort(function (a, b) { return a.rackNo - b.rackNo; });
        rackGroups.forEach(function (g) { g.items.sort(function (a, b) { return a.levelNo - b.levelNo; }); });
        areas.sort(function (a, b) { return (a.area.code || '').localeCompare(b.area.code || ''); });
        return { racks: rackGroups, areas: areas };
    }

    function bind(rackSelect, levelSelect, locations) {
        var groups = buildGroups(locations || []);
        var byKey = {};
        groups.racks.concat(groups.areas).forEach(function (g) { byKey[g.key] = g; });

        function renderGroups() {
            var current = rackSelect.value;
            rackSelect.innerHTML = '';
            if (groups.racks.length > 0) {
                var rackOpt = document.createElement('optgroup');
                rackOpt.label = PmcWhI18n.t('rackGroupLabel');
                groups.racks.forEach(function (g) {
                    var opt = document.createElement('option');
                    opt.value = g.key;
                    opt.textContent = PmcWhI18n.t('rackPrefix') + g.rackNo;
                    rackOpt.appendChild(opt);
                });
                rackSelect.appendChild(rackOpt);
            }
            if (groups.areas.length > 0) {
                var areaOpt = document.createElement('optgroup');
                areaOpt.label = PmcWhI18n.t('areaGroupLabel');
                groups.areas.forEach(function (g) {
                    var opt = document.createElement('option');
                    opt.value = g.key;
                    opt.textContent = g.area.code;
                    areaOpt.appendChild(opt);
                });
                rackSelect.appendChild(areaOpt);
            }
            if (current && byKey[current]) rackSelect.value = current;
            renderLevels();
        }

        function renderLevels() {
            var g = byKey[rackSelect.value];
            levelSelect.innerHTML = '';
            if (!g) return;
            g.items.forEach(function (loc) {
                var opt = document.createElement('option');
                opt.value = loc.locationId;
                opt.textContent = isArea(loc) ? loc.code : PmcWhI18n.t('levelPrefix') + loc.levelNo + ' (' + loc.code + ')';
                levelSelect.appendChild(opt);
            });
        }

        rackSelect.addEventListener('change', renderLevels);
        PmcWhI18n.onChange(renderGroups);
        renderGroups();

        return {
            selectLocation: function (locationId) {
                var loc = (locations || []).filter(function (l) { return String(l.locationId) === String(locationId); })[0];
                if (!loc) return;
                rackSelect.value = groupKey(loc);
                renderLevels();
                levelSelect.value = loc.locationId;
            }
        };
    }

    window.PmcLocationPicker = { bind: bind };
})();
