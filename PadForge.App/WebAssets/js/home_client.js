// PadForge Web Controller: the phone's home page (#574). The layout this
// phone used last is one button, four common layouts sit under it, and the
// rest open under More Layouts. A tile picks a layout and Continue opens it.
// Under the tiles are the colorways of the picked layout: a dot for each
// plain one, and a sheet with all of them. The viewer's name (#555) is
// kept here for the controller, Browser Gamepad and builder pages to send.
(function () {
    "use strict";

    var NAME_KEY = "padforge_viewer_name";
    var LAST_KEY = "padforge_last_layout";
    var COLORWAYS_KEY = "padforge_colorways";

    // A custom pad's picture: the builder's card icon (#296 phase 4).
    var CUSTOM_GLYPH = '<svg class="glyph" viewBox="0 0 32 32" fill="none" stroke="currentColor" stroke-width="1.87" aria-hidden="true">' +
        '<rect x="4" y="7" width="24" height="18" rx="4"/><circle cx="22" cy="14" r="2" fill="currentColor"/>' +
        '<circle cx="10" cy="18" r="3"/></svg>';

    // What /api/colorways lists, by layout: the dots, and every colorway under
    // its heading. Null until it has come.
    var listed = null;
    var listedText = "";

    function colorwaysOf(key) {
        return listed && Object.prototype.hasOwnProperty.call(listed, key) ? listed[key] : null;
    }

    // A layout's colorway, or null. The one without an ID is the look the
    // controller has without a choice.
    function colorwayOf(key, id) {
        var all = colorwaysOf(key), found = null;
        if (all) all.groups.forEach(function (group) {
            group.colorways.forEach(function (c) { if (c.id === id) found = c; });
        });
        return found;
    }

    // The colorway's ID when the layout has it, else "". What this phone
    // stored counts until the list has come, and the server draws the
    // controller's own look for an ID it does not have.
    function knownFinish(key, finish) {
        return !listed || colorwayOf(key, finish) ? finish : "";
    }

    // Where Continue goes: the tile's page, with the colorway when it is not
    // the controller's own look.
    function continueHref(href, key, finish) {
        finish = href.indexOf("?") > 0 ? knownFinish(key, finish) : "";
        return finish ? href + "&finish=" + encodeURIComponent(finish) : href;
    }

    // A layout's controller in a colorway, small. The list names the address
    // that a browser keeps.
    function pictureOf(key, finish) {
        var c = colorwayOf(key, finish);
        return "/img/" + (c ? c.picture : "colorways/" + key + ".png" + (finish ? "?finish=" + encodeURIComponent(finish) : ""));
    }

    // The choice this phone made last, or null. Junk reads as none.
    function parseLast(raw) {
        if (!raw) return null;
        var v;
        try { v = JSON.parse(raw); } catch (e) { return null; }
        if (!v || typeof v !== "object" || typeof v.key !== "string" || !v.key) return null;
        return {
            key: v.key,
            finish: typeof v.finish === "string" ? v.finish : "",
            name: typeof v.name === "string" ? v.name : ""
        };
    }

    // The colorway this phone chose last on each layout. Junk reads as none.
    function parseColorways(raw) {
        var kept = {}, v = null;
        try { v = JSON.parse(raw); } catch (e) { }
        if (v && typeof v === "object")
            for (var key in v) if (typeof v[key] === "string") kept[key] = v[key];
        return kept;
    }

    // What Continue keeps, or null for Build Your Own: an unsaved pad has
    // nothing to come back to.
    function lastRecord(key, finish, name) {
        if (key === "build") return null;
        return JSON.stringify({ key: key, finish: knownFinish(key, finish), name: name });
    }

    // The More Layouts line: the first four names and how many follow.
    function summaryText(names) {
        if (names.length <= 4) return names.join(", ");
        return names.slice(0, 4).join(", ") + " and " + (names.length - 4) + " more";
    }

    // ── The page ──
    var el = {};
    var tiles = [];        // every tile, a custom pad's included
    var chosen = null;     // the pick: { key, href, name, tile }
    var last = null;       // the stored choice, while it still names a tile
    var finishFor = {};    // the colorway picked on each layout
    var answered = false;  // the list has come, or none will
    var sight = null;      // tells which pictures of the sheet are in view

    function itemOf(tile) {
        return {
            key: tile.getAttribute("data-key"),
            href: tile.getAttribute("data-href"),
            name: tile.querySelector(".name").textContent,
            tile: tile
        };
    }

    function tileFor(key) {
        for (var i = 0; i < tiles.length; i++)
            if (tiles[i].getAttribute("data-key") === key) return tiles[i];
        return null;
    }

    function motion() {
        return window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches
            ? "auto" : "smooth";
    }

    // A layout tile's controller in its colorway. The picture there stays
    // until the new one has come, and a newer choice wins over an older
    // answer.
    function draw(tile) {
        var box = tile.querySelector(".preview");
        if (!box) return;
        var key = box.getAttribute("data-layout"), wanted = pictureOf(key, finishFor[key] || "");
        if (box.getAttribute("data-want") === wanted) return;
        box.setAttribute("data-want", wanted);
        var picture = new Image();
        picture.alt = "";
        picture.onload = function () {
            if (box.getAttribute("data-want") !== wanted) return;
            box.innerHTML = "";
            box.appendChild(picture);
        };
        // No picture came, so the box asks again at its next draw. Left
        // marked as asked, it never did, and the tile stayed empty for as
        // long as the page was open.
        picture.onerror = function () {
            if (box.getAttribute("data-want") === wanted) box.removeAttribute("data-want");
        };
        picture.src = wanted;
    }

    // The controllers on the page, those under More Layouts once it is open.
    // They wait for the list, which names the address of each picture as it
    // is now.
    function drawTiles() {
        if (!answered) return;
        tiles.forEach(function (tile) {
            if (!el.moreGrid.hidden || !el.moreGrid.contains(tile)) draw(tile);
        });
    }

    // The pick on the page: the tile's edge, Continue's words, the colorways.
    function show(rebuild) {
        for (var i = 0; i < tiles.length; i++)
            tiles[i].setAttribute("aria-pressed", tiles[i] === chosen.tile ? "true" : "false");
        el.continueName.textContent = "Continue with " + chosen.name;
        el.continueNote.hidden = !(last && last.key === chosen.key);
        if (rebuild) buildColorways();
    }

    // A controller with one look has nothing to pick.
    function buildColorways() {
        var all = colorwaysOf(chosen.key), count = 0;
        if (all) all.groups.forEach(function (group) { count += group.colorways.length; });
        el.colorwaySection.hidden = count < 2;
        el.colorwayDots.innerHTML = "";
        if (count < 2) return;
        all.dots.forEach(function (d) {
            var dot = document.createElement("button");
            dot.type = "button";
            dot.className = "dotb";
            dot.title = d.name;
            dot.setAttribute("aria-label", d.name);
            dot.setAttribute("data-finish", d.id);
            var swatch = document.createElement("span");
            swatch.style.background = d.color;
            dot.appendChild(swatch);
            dot.addEventListener("click", function () { pickFinish(d.id); });
            el.colorwayDots.appendChild(dot);
        });
        el.allButton.hidden = count === all.dots.length;
        el.allSummary.textContent = all.groups.map(function (group) {
            return group.name + " (" + group.colorways.length + ")";
        }).join(", ");
        showFinish();
    }

    // The picked colorway: its name, its dot and its tile in the sheet. They
    // stay where they are, so the one under a finger or the keyboard keeps
    // its focus.
    function showFinish() {
        var finish = finishFor[chosen.key] || "", c = colorwayOf(chosen.key, finish);
        el.colorwayName.textContent = c ? c.name : "";
        [el.colorwayDots, el.sheetList].forEach(function (part) {
            var all = part.querySelectorAll("[data-finish]");
            for (var i = 0; i < all.length; i++)
                all[i].setAttribute("aria-pressed", all[i].getAttribute("data-finish") === finish ? "true" : "false");
        });
    }

    function pickFinish(finish) {
        finishFor[chosen.key] = finish;
        showFinish();
        if (chosen.tile) draw(chosen.tile);
    }

    // ── All colorways ──

    // The sheet lists the picked layout's colorways under their headings.
    function buildSheet() {
        if (sight) sight.disconnect();
        el.sheetTitle.textContent = chosen.name + " Colorways";
        el.sheetJumps.innerHTML = "";
        el.sheetList.innerHTML = "";
        var groups = colorwaysOf(chosen.key).groups;
        el.sheetJumps.hidden = groups.length < 2;
        groups.forEach(function (group, i) {
            var part = document.createElement("section"), head = document.createElement("h3"), shots = document.createElement("div");
            head.id = "group" + i;
            head.className = "head";
            head.textContent = group.name;
            part.setAttribute("aria-labelledby", head.id);
            shots.className = "shots";
            group.colorways.forEach(function (c) { shots.appendChild(shotOf(c)); });
            part.appendChild(head);
            part.appendChild(shots);
            el.sheetList.appendChild(part);

            var jump = document.createElement("button");
            jump.type = "button";
            jump.className = "jump";
            jump.textContent = group.name;
            jump.addEventListener("click", function () {
                part.scrollIntoView({ block: "start", behavior: motion() });
                stand(shots.firstChild);
            });
            el.sheetJumps.appendChild(jump);
        });
        showFinish();
    }

    function shotOf(c) {
        var shot = document.createElement("button"), picture = document.createElement("img"), name = document.createElement("span");
        shot.type = "button";
        shot.className = "shot";
        shot.tabIndex = -1;
        shot.setAttribute("data-finish", c.id);
        picture.alt = "";
        picture.setAttribute("data-src", "/img/" + c.picture);
        picture.onload = function () {
            picture.className = "in";
            if (sight) sight.unobserve(picture);
        };
        name.textContent = c.name;
        shot.appendChild(picture);
        shot.appendChild(name);
        shot.addEventListener("click", function () {
            pickFinish(c.id);
            closeSheet();
        });
        if (sight) sight.observe(picture);
        else picture.src = picture.getAttribute("data-src");
        return shot;
    }

    // A picture is asked for as its tile comes near, and let go when the tile
    // has left before the picture came. So a list that flies past asks for
    // the pictures where it stops.
    function look(seen) {
        seen.forEach(function (s) {
            var picture = s.target;
            if (s.isIntersecting) picture.src = picture.getAttribute("data-src");
            else if (!picture.complete) picture.removeAttribute("src");
        });
    }

    // The Tab key reaches one tile of the sheet, and the arrow keys go on
    // from there.
    function stand(shot) {
        var was = el.sheetList.querySelector('[tabindex="0"]');
        if (was) was.tabIndex = -1;
        shot.tabIndex = 0;
    }

    // A colorway's tile takes the keyboard, or the first one does when there
    // is none of it.
    function standAt(finish) {
        var shots = el.sheetList.querySelectorAll(".shot"), shot = shots[0];
        for (var i = 0; i < shots.length; i++) if (shots[i].getAttribute("data-finish") === finish) shot = shots[i];
        stand(shot);
        shot.focus({ preventScroll: true });
        return shot;
    }

    // The tile a key leads to, by its place in the list: the next one, the
    // one nearest in the row below, also past a heading, or an end.
    function led(shots, at, key) {
        if (key === "ArrowRight") return Math.min(at + 1, shots.length - 1);
        if (key === "ArrowLeft") return Math.max(at - 1, 0);
        if (key === "Home") return 0;
        if (key === "End") return shots.length - 1;
        var step = key === "ArrowDown" ? 1 : key === "ArrowUp" ? -1 : 0;
        if (!step) return -1;
        var here = shots[at].getBoundingClientRect(), row = null, near = at, far = Infinity;
        for (var i = at + step; i >= 0 && i < shots.length; i += step) {
            var r = shots[i].getBoundingClientRect();
            if (r.top === here.top) continue;
            if (row === null) row = r.top;
            if (r.top !== row) break;
            if (Math.abs(r.left - here.left) < far) { near = i; far = Math.abs(r.left - here.left); }
        }
        return near;
    }

    function onSheetKey(e) {
        // A browser with dialogs closes one by itself.
        if (e.key === "Escape" && !el.sheet.showModal) { closeSheet(); return; }
        var shots = el.sheetList.querySelectorAll(".shot"), at = Array.prototype.indexOf.call(shots, document.activeElement);
        var to = at < 0 ? -1 : led(shots, at, e.key);
        if (to < 0) return;
        e.preventDefault();
        stand(shots[to]);
        shots[to].focus();
    }

    // The sheet opens where the picked colorway is.
    function openSheet() {
        buildSheet();
        if (el.sheet.showModal) el.sheet.showModal(); else el.sheet.setAttribute("open", "");
        var shot = standAt(finishFor[chosen.key] || ""), high = el.sheetList.clientHeight;
        el.sheetList.scrollTop = shot.offsetTop + shot.offsetHeight <= high ? 0 : shot.offsetTop - (high - shot.offsetHeight) / 2;
        loadColorways();
    }

    // The open sheet with a list that changed. It stays where it is scrolled,
    // and the keyboard on the colorway it was on.
    function rebuildSheet() {
        if (el.colorwaySection.hidden) { closeSheet(); return; }
        var top = el.sheetList.scrollTop, at = el.sheetList.querySelector('[tabindex="0"]').getAttribute("data-finish");
        buildSheet();
        standAt(at);
        el.sheetList.scrollTop = top;
    }

    function closeSheet() {
        if (el.sheet.close) { el.sheet.close(); return; }
        el.sheet.removeAttribute("open");
        onSheetClosed();
    }

    function onSheetClosed() {
        el.allButton.focus({ preventScroll: true });
    }

    // The list of the server. It changes when PadForge's user adds a
    // colorway file or changes one, so the sheet asks again as it opens.
    function loadColorways() {
        var xhr = new XMLHttpRequest();
        xhr.open("GET", "/api/colorways", true);
        xhr.onloadend = function () {
            if (xhr.status === 200 && xhr.responseText !== listedText) take(xhr.responseText);
            answered = true;
            drawTiles();
        };
        xhr.send();
    }

    function take(list) {
        try { listed = JSON.parse(list); } catch (e) { return; }
        listedText = list;
        for (var key in finishFor) finishFor[key] = knownFinish(key, finishFor[key]);
        buildColorways();
        if (el.sheet.hasAttribute("open")) rebuildSheet();
    }

    function pick(tile) {
        var same = chosen && chosen.tile === tile;
        chosen = itemOf(tile);
        show(!same);
        reveal();
        if (answered && !listed) loadColorways();
    }

    // Scrolls a part to the top of the screen, 20 px down, and below the
    // colorways where they stay on screen (a phone on its side).
    function bringToTop(part) {
        var cover = 0;
        if (!el.colorwaySection.hidden && window.getComputedStyle(el.colorwaySection).position === "sticky")
            cover = el.colorwaySection.getBoundingClientRect().height;
        var y = window.pageYOffset + part.getBoundingClientRect().top - cover - 20;
        window.scrollTo({ top: Math.max(0, y), behavior: motion() });
    }

    // After a pick made further down the page, Continue comes into view.
    function reveal() {
        var r = el.continueButton.getBoundingClientRect();
        if (r.top < 0 || r.bottom > window.innerHeight) bringToTop(el.continueButton);
    }

    function setMore(open, scroll) {
        el.moreGrid.hidden = !open;
        el.moreSummary.hidden = open;
        el.moreButton.setAttribute("aria-expanded", open ? "true" : "false");
        if (!open) return;
        drawTiles();
        if (scroll) bringToTop(el.moreButton);
    }

    function go() {
        var finish = finishFor[chosen.key] || "";
        var record = lastRecord(chosen.key, finish, chosen.name);
        if (record) {
            try {
                localStorage.setItem(LAST_KEY, record);
                localStorage.setItem(COLORWAYS_KEY, JSON.stringify(finishFor));
            } catch (e) { }
        }
        location.href = continueHref(chosen.href, chosen.key, finish);
    }

    function summarize() {
        var names = [];
        var inside = el.moreGrid.querySelectorAll(".lay .name");
        for (var i = 0; i < inside.length; i++) names.push(inside[i].textContent);
        el.moreSummary.textContent = summaryText(names);
    }

    function wireTile(tile) {
        tiles.push(tile);
        tile.addEventListener("click", function () { pick(tile); });
    }

    // A custom pad built on this server (#296 phase 4), a tile under More.
    function addCustomTile(pad) {
        var tile = document.createElement("button");
        tile.type = "button";
        tile.className = "lay";
        tile.setAttribute("aria-pressed", "false");
        tile.setAttribute("data-key", "custom:" + pad.id);
        tile.setAttribute("data-href", "/custom.html?id=" + encodeURIComponent(pad.id));
        tile.innerHTML = CUSTOM_GLYPH + '<span class="name"></span><span class="line"></span>';
        var count = pad.widgets ? pad.widgets.length : 0;
        tile.querySelector(".name").textContent = pad.name || "Custom Pad";
        tile.querySelector(".line").textContent = "Custom pad (" + count + (count === 1 ? " widget)" : " widgets)");
        el.moreGrid.appendChild(tile);
        wireTile(tile);
    }

    // The custom pads, then the stored pick when it was one of them.
    function loadCustomPads(pending) {
        var xhr = new XMLHttpRequest();
        xhr.open("GET", "/api/custom-layouts", true);
        xhr.onload = function () {
            if (xhr.status !== 200) return;
            var list;
            try { list = JSON.parse(xhr.responseText); } catch (e) { return; }
            if (!Array.isArray(list)) return;
            list.forEach(function (pad) { if (pad && pad.id) addCustomTile(pad); });
            summarize();
            if (!pending) return;
            var tile = tileFor(pending);
            if (!tile) {
                // The pad was deleted: forget it, and offer the first layout
                // unless another one was picked meanwhile.
                try { localStorage.removeItem(LAST_KEY); } catch (e) { }
                last = null;
                var fallback = chosen.key === pending;
                if (fallback) chosen = itemOf(tiles[0]);
                show(fallback);
            } else if (chosen.key === pending) {
                chosen = itemOf(tile);
                show(true);
                setMore(true, false);
            }
        };
        xhr.send();
    }

    function wireName() {
        var input = el.viewerName;
        try { input.value = localStorage.getItem(NAME_KEY) || ""; } catch (e) { }
        input.addEventListener("input", function () {
            try { localStorage.setItem(NAME_KEY, input.value.trim()); } catch (e) { }
        });
        // The keyboard's Done closes it. The name is already kept.
        input.addEventListener("keydown", function (e) {
            if (e.key === "Enter") input.blur();
        });
    }

    function start() {
        ["viewerName", "continueButton", "continueName", "continueNote",
            "colorwaySection", "colorwayName", "colorwayDots", "allButton", "allSummary",
            "sheet", "sheetTitle", "sheetClose", "sheetJumps", "sheetList",
            "moreButton", "moreSummary", "moreGrid"].forEach(function (id) {
            el[id] = document.getElementById(id);
        });
        wireName();
        var stock = document.querySelectorAll(".lay");
        for (var i = 0; i < stock.length; i++) wireTile(stock[i]);
        summarize();

        var raw = null, kept = null;
        try {
            raw = localStorage.getItem(LAST_KEY);
            kept = localStorage.getItem(COLORWAYS_KEY);
        } catch (e) { }
        last = parseLast(raw);
        finishFor = parseColorways(kept);
        var pending = null;
        var tile = last ? tileFor(last.key) : null;
        if (tile) {
            finishFor[last.key] = last.finish;
            chosen = itemOf(tile);
        } else if (last && last.key.indexOf("custom:") === 0) {
            // A custom pad, named as it was stored until the server's list
            // says it is still there.
            pending = last.key;
            chosen = { key: last.key, href: "/custom.html?id=" + encodeURIComponent(last.key.slice(7)),
                name: last.name || "Custom Pad", tile: null };
        } else {
            last = null;
            chosen = itemOf(tiles[0]);
        }
        show(true);
        if (chosen.tile && el.moreGrid.contains(chosen.tile)) setMore(true, false);

        el.moreButton.addEventListener("click", function () { setMore(el.moreGrid.hidden, true); });
        el.continueButton.addEventListener("click", go);
        el.allButton.addEventListener("click", openSheet);
        el.sheetClose.addEventListener("click", closeSheet);
        el.sheet.addEventListener("close", onSheetClosed);
        el.sheet.addEventListener("keydown", onSheetKey);
        el.sheet.addEventListener("click", function (e) { if (e.target === el.sheet) closeSheet(); });
        if (window.IntersectionObserver) sight = new IntersectionObserver(look, { root: el.sheetList, rootMargin: "240px 0px" });
        loadColorways();
        loadCustomPads(pending);
    }

    document.addEventListener("DOMContentLoaded", start);
})();
