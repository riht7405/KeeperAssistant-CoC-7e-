// ─────────────────────────────────────────────────────────────────────────────
// Ассистент Хранителя — движок бесконечного холста (Фаза 3, ТЗ п. 4.3).
//
// Отрисовка 500+ объектов на HTML5 Canvas через Konva.js (решение №2 из
// Architecture Review): Blazor передаёт только координаты и метаданные, вся
// pointer-механика (pan/zoom/перетаскивание/выделение) живёт здесь — ре-рендеров
// Blazor на каждый кадр мыши нет. Konva подключён локально (wwwroot/lib/konva),
// внешних CDN нет — офлайн-требование ТЗ п. 7.
//
// Обмен с .NET (CanvasBoard.razor) через DotNetObjectReference:
//   движок → OnCreate/OnUpdate/OnMove/OnDelete/OnEdit/OnPlaceToken/OnFilesDropped/
//            OnSelectionChanged/OnPreview/OnCursor/OnCamera/OnTokenOpen/
//            OnContextMenu/OnError
//   .NET → applyObjects/removeObjects/resync/applyPreview/showCursor/hideCursor/
//          setTool/setBoard/setViewport/fitToScreen/zoomIn/zoomOut/setMinimapVisible/
//          startConnect/duplicate/deleteObjects/setLocked/setVisible/setColor/
//          bringToFront/sendToBack/copySelection/pasteClipboard/undo/redo/
//          exportPng/exportJson/addImage/addToken/getViewport
// ─────────────────────────────────────────────────────────────────────────────

(function () {
    "use strict";

    var MIN_SCALE = 0.1;
    var MAX_SCALE = 4;
    var HISTORY_LIMIT = 60;
    var PREVIEW_INTERVAL = 90;   // мс между эфемерными кадрами перетаскивания (ТЗ п. 6)
    var CURSOR_INTERVAL = 60;    // мс между кадрами курсора

    var engines = {}; // canvasId -> engine

    function uuid() {
        if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
        return "xxxxxxxx-xxxx-4xxx-y-xxx-xxxxxxxxxxxx".replace(/[xy]/g, function (c) {
            var r = Math.random() * 16 | 0;
            return (c === "x" ? r : (r & 0x3 | 0x8)).toString(16);
        });
    }

    function clamp(v, min, max) { return Math.max(min, Math.min(max, v)); }

    function initialsOf(name) {
        if (!name) return "?";
        var parts = String(name).trim().split(/\s+/);
        if (parts.length === 1) return parts[0].substring(0, 1).toUpperCase();
        return (parts[0].substring(0, 1) + parts[parts.length - 1].substring(0, 1)).toUpperCase();
    }

    function createEngine(canvasId, dotnetRef, options) {
        var host = document.getElementById(canvasId);
        if (!host || engines[canvasId]) return false;

        var NOTE_FILL = "#f5e9c8";
        var NOTE_INK = "#241d12";
        var ACCENT = "#b3542e";
        var CONN_COLOR = "#9c8f7d";
        var SHAPE_COLORS = ["#b3542e", "#7c5cd6", "#3f7fb5", "#4f8f4f", "#a04a4a"];
        var USER_COLORS = ["#e0b973", "#8fb5d9", "#9cc28a", "#c98ab6", "#d98f6a", "#8fd0c0"];
        var TOOL_LABELS = {
            select: "Выбор", hand: "Рука", note: "Заметка", text: "Текст", image: "Изображение",
            token: "Токен", "shape-rect": "Прямоугольник", "shape-circle": "Круг",
            "shape-line": "Линия", "shape-arrow": "Стрелка", connect: "Связь", eraser: "Ластик"
        };
        var MINIMAP_COLORS = {
            note: "#c9a35f", handout: "#9a7fd6", text: "#b3a68c",
            image: "#6f9ac2", token: "#8fae74", shape: "#b25b4c"
        };
        var CURSOR_SVG = '<svg viewBox="0 0 24 24"><path d="M4 2l16 12.5-7.2 1.1L9 22z"/></svg>';

        function userColor(userId) {
            var s = String(userId || ""), h = 0;
            for (var i = 0; i < s.length; i++) h = (h * 31 + s.charCodeAt(i)) >>> 0;
            return USER_COLORS[h % USER_COLORS.length];
        }

        var stage = new Konva.Stage({ container: host, width: host.clientWidth, height: host.clientHeight });
        var gridLayer = new Konva.Layer({ listening: false });
        var connLayer = new Konva.Layer({ listening: false });
        var mainLayer = new Konva.Layer();
        var uiLayer = new Konva.Layer({ listening: false });
        stage.add(gridLayer);
        stage.add(connLayer);
        stage.add(mainLayer);
        stage.add(uiLayer);

        var view = { x: 0, y: 0, scale: 1 };         // камера: смещение и масштаб
        var board = { gridVisible: !!options.gridVisible, gridSize: options.gridSize || 40 };
        var objects = {};                            // id -> { dto, node }
        var tool = "select";
        var selection = [];                          // id[]
        var history = [];                            // [{id, state|null}] ×2
        var redoStack = [];
        var clipboard = [];                          // сериализованные объекты

        var transformer = new Konva.Transformer({
            rotateEnabled: false,
            keepRatio: false,
            ignoreStroke: true,
            padding: 7,
            anchorSize: 11,
            anchorCornerRadius: 3,
            borderStroke: ACCENT,
            borderStrokeWidth: 1.4,
            anchorStroke: "#8a6434",
            anchorStrokeWidth: 1.2,
            anchorFill: "#f5e9c8"
        });
        transformer.hide();
        uiLayer.add(transformer);

        var images = {};          // url -> HTMLImageElement (кэш)
        var marquee = null;       // рамка выделения
        var marqueeBase = [];
        var panning = null;
        var spaceDown = false;
        var connectFrom = null;
        var connectLine = null;
        var shapeDraft = null;
        var editors = {};         // id -> { ta }
        var draggingIds = {};
        var dragStarts = {};      // id -> { x, y, state }

        // эфемерная синхронизация
        var previewTimer = null, pendingPreview = null, lastPreviewSent = 0;
        var cursorTimer = null, pendingCursor = null;
        var remoteCursors = {};   // userId -> { el, label, x, y }
        var remoteSelection = {}; // userId -> id[]
        var remoteSelNodes = [];
        var cameraSaveTimer = null;
        var minimapVisible = false;
        var minimapMeta = null;
        var destroyed = false;

        // ── Координаты ──

        // px/py приходят уже относительно контейнера сцены (stage.getPointerPosition),
        // поэтому прямоугольник контейнера повторно НЕ вычитается — двойной сдвиг
        // смещал все создаваемые объекты на положение холста на странице.
        function screenToWorld(px, py) {
            return { x: (px - view.x) / view.scale, y: (py - view.y) / view.scale };
        }

        function worldToScreen(wx, wy) {
            return { x: wx * view.scale + view.x, y: wy * view.scale + view.y };
        }

        function applyView() {
            stage.scale({ x: view.scale, y: view.scale });
            stage.position({ x: view.x, y: view.y });
            stage.batchDraw();
            drawGrid();
            updateEditorPositions();
            updateRemoteCursorDom();
            scheduleMinimap();
            scheduleCameraSave();
            scheduleZoomLabel();
        }

        // Живой индикатор масштаба в Blazor (троттлинг 250 мс — перерисовок не плодит)
        var zoomLabelTimer = null;
        function scheduleZoomLabel() {
            if (zoomLabelTimer) return;
            zoomLabelTimer = setTimeout(function () {
                zoomLabelTimer = null;
                safeInvoke("OnZoom", view.scale);
            }, 250);
        }

        function setView(x, y, scale) {
            view.x = x; view.y = y;
            view.scale = clamp(scale || view.scale, MIN_SCALE, MAX_SCALE);
            applyView();
        }

        function zoomAt(px, py, factor) {
            // px/py — относительно контейнера сцены (см. screenToWorld).
            var old = view.scale;
            var next = clamp(old * factor, MIN_SCALE, MAX_SCALE);
            if (next === old) return;
            var mx = px, my = py;
            view.x = mx - ((mx - view.x) / old) * next;
            view.y = my - ((my - view.y) / old) * next;
            view.scale = next;
            applyView();
        }

        // ── Сетка (ТЗ п. 4.3: опциональная, с настройкой шага) ──

        var gridShape = new Konva.Shape({
            sceneFunc: function (ctx) {
                if (!board.gridVisible) return;
                var step = board.gridSize * view.scale;
                if (step < 9) return;
                var w = stage.width(), h = stage.height();
                // мелкая сетка — едва заметные линии;
                // каждая пятая — тёплая латунная опорная линия (читать масштаб легче)
                var big = step * 5;
                var ox = view.x % step, oy = view.y % step;
                var oxB = view.x % big, oyB = view.y % big;
                ctx.beginPath();
                for (var x = ox; x <= w; x += step) { ctx.moveTo(Math.round(x) + 0.5, 0); ctx.lineTo(Math.round(x) + 0.5, h); }
                for (var y = oy; y <= h; y += step) { ctx.moveTo(0, Math.round(y) + 0.5); ctx.lineTo(w, Math.round(y) + 0.5); }
                ctx.strokeStyle = view.scale > 0.5 ? "rgba(156,143,125,0.10)" : "rgba(156,143,125,0.06)";
                ctx.lineWidth = 1;
                ctx.stroke();
                ctx.beginPath();
                for (var xb = oxB; xb <= w; xb += big) { ctx.moveTo(Math.round(xb) + 0.5, 0); ctx.lineTo(Math.round(xb) + 0.5, h); }
                for (var yb = oyB; yb <= h; yb += big) { ctx.moveTo(0, Math.round(yb) + 0.5); ctx.lineTo(w, Math.round(yb) + 0.5); }
                ctx.strokeStyle = view.scale > 0.5 ? "rgba(201,163,95,0.15)" : "rgba(201,163,95,0.08)";
                ctx.stroke();
            }
        });
        gridLayer.add(gridShape);

        function setBoard(gridVisible, gridSize) {
            board.gridVisible = gridVisible;
            board.gridSize = gridSize || 40;
            drawGrid();
        }

        function drawGrid() { gridLayer.batchDraw(); }

        // ── Права (сервер — арбитр; здесь — для мгновенного UX) ──

        function canManage() { return !!options.canManage; }
        function canCreate() { return !!options.canManage || !!options.canCreateContent; }
        function isOwn(dto) { return dto.createdBy && dto.createdBy === options.userId; }

        function ownToken(dto) {
            return dto.type === "token" && dto.data && dto.data.actorId &&
                options.ownActorIds && options.ownActorIds.indexOf(String(dto.data.actorId)) !== -1;
        }

        function nodeMovable(dto) {
            if (dto.locked) return false; // заблокированное не двигается ни кем (сначала снять замок)
            if (canManage()) return true;
            if (ownToken(dto)) return true;
            return canCreate() && isOwn(dto);
        }

        function nodeTextEditable(dto) {
            if (dto.type !== "note" && dto.type !== "text" && dto.type !== "handout") return false;
            if (dto.locked) return false;
            if (canManage()) return true;
            return canCreate() && isOwn(dto);
        }

        // ── Сериализация ──

        function serializeDto(dto) {
            return {
                id: dto.id, type: dto.type, x: dto.x, y: dto.y, w: dto.w, h: dto.h, z: dto.z,
                visibleToPlayers: dto.visibleToPlayers, locked: dto.locked,
                author: dto.author, createdBy: dto.createdBy,
                data: JSON.parse(JSON.stringify(dto.data || {}))
            };
        }

        function stateOf(id) {
            var e = objects[id];
            return e ? serializeDto(e.dto) : null;
        }

        function snapEntries(ids) {
            return ids.map(function (id) { return { id: id, state: stateOf(id) }; });
        }

        function stateToDto(s) {
            return {
                id: s.id, type: s.type, x: s.x, y: s.y, w: s.w, h: s.h, z: s.z,
                visibleToPlayers: s.visibleToPlayers, locked: s.locked,
                author: s.author, createdBy: s.createdBy,
                data: JSON.parse(JSON.stringify(s.data || {})), _url: s._url || null
            };
        }

        // ── История (Undo/Redo — ТЗ п. 4.3) ──

        function pushHistory(before, after) {
            history.push({ before: before, after: after });
            if (history.length > HISTORY_LIMIT) history.shift();
            redoStack.length = 0;
        }

        function undo() {
            var entry = history.pop();
            if (!entry) return;
            redoStack.push(entry);
            applyEntries(entry.before);
        }

        function redo() {
            var entry = redoStack.pop();
            if (!entry) return;
            history.push(entry);
            applyEntries(entry.after);
        }

        function applyEntries(entries) {
            entries.forEach(function (en) {
                if (en.state === null) {
                    if (objects[en.id]) {
                        remove([en.id]);
                        safeInvoke("OnDelete", [en.id]);
                    }
                } else {
                    if (!objects[en.id]) {
                        upsert(stateToDto(en.state));
                        safeInvoke("OnCreate", serializeDto(objects[en.id].dto));
                    }
                    applyState(en.state);
                    // Полный снимок состояния: undo должен откатывать и геометрию,
                    // и флаги видимости/блокировки, и порядок (ТЗ п. 4.3 Undo/Redo).
                    safeInvoke("OnUpdate", {
                        id: en.id, x: en.state.x, y: en.state.y, w: en.state.w, h: en.state.h, z: en.state.z,
                        data: en.state.data,
                        visibleToPlayers: canManage() ? en.state.visibleToPlayers : undefined,
                        locked: canManage() ? en.state.locked : undefined
                    });
                }
            });
            restack();
            setSelection(selection.filter(function (id) { return objects[id]; }));
            mainLayer.batchDraw();
            updateConnectionsFor(entries.map(function (en) { return en.id; }));
            scheduleMinimap();
        }

        function applyState(s) {
            var e = objects[s.id];
            if (!e) return;
            e.dto.x = s.x; e.dto.y = s.y; e.dto.w = s.w; e.dto.h = s.h; e.dto.z = s.z;
            e.dto.visibleToPlayers = s.visibleToPlayers; e.dto.locked = s.locked;
            e.dto.data = JSON.parse(JSON.stringify(s.data || {}));
            e.node.position({ x: s.x, y: s.y });
            e.node.width(s.w);
            e.node.height(s.h);
            if (e.dto.type === "connection") e.node._applyConn(e.dto);
            else if (e.node._apply) e.node._apply(e.dto);
            refreshNodeState(s.id);
        }

        // ── Изображения ──

        function getImage(url, cb) {
            var cached = images[url];
            if (cached) {
                if (cached.failed) { cb(null, false); return; }
                if (cached.complete && cached.naturalWidth > 0) { cb(cached, true); return; }
                cached.addEventListener("load", function () { cb(cached, true); });
                return;
            }
            var img = new Image();
            images[url] = img;
            img.onload = function () { cb(img, true); };
            img.onerror = function () { img.failed = true; cb(null, false); };
            img.src = url;
        }

        // ── Построение узлов по типам (ТЗ п. 4.3) ──

        function buildNode(dto) {
            var group = new Konva.Group({ id: dto.id, x: dto.x, y: dto.y });
            var data = dto.data || {};

            if (dto.type === "note") {
                var rect = new Konva.Rect({
                    width: dto.w, height: dto.h, cornerRadius: 6,
                    fill: data.color || NOTE_FILL,
                    stroke: "rgba(0,0,0,0.35)", strokeWidth: 1,
                    shadowColor: "rgba(0,0,0,0.35)", shadowBlur: 6, shadowOpacity: 0.35, shadowOffset: { x: 2, y: 2 }
                });
                var text = new Konva.Text({
                    x: 10, y: 8, width: dto.w - 20, height: dto.h - 16,
                    text: data.text || "", fontSize: 13, lineHeight: 1.35,
                    fill: NOTE_INK, wrapping: "word"
                });
                group.add(rect);
                group.add(text);
                group._apply = function (d) {
                    rect.size({ width: d.w, height: d.h });
                    rect.fill(d.data.color || NOTE_FILL);
                    text.size({ width: d.w - 20, height: d.h - 16 });
                    text.text(d.data.text || "");
                };
            } else if (dto.type === "handout") {
                var hrect = new Konva.Rect({
                    width: dto.w, height: dto.h, cornerRadius: 6,
                    fill: data.color || "#e8dfef", stroke: "#7c5cd6", strokeWidth: 1.4,
                    shadowColor: "rgba(0,0,0,0.35)", shadowBlur: 6, shadowOpacity: 0.35, shadowOffset: { x: 2, y: 2 }
                });
                var htitle = new Konva.Text({
                    x: 10, y: 8, width: dto.w - 20, height: 16,
                    text: "❖ " + (data.title || "Раздатка"), fontSize: 12, fontStyle: "bold", fill: "#4a3d78"
                });
                var htext = new Konva.Text({
                    x: 10, y: 28, width: dto.w - 20, height: dto.h - 36,
                    text: data.text || "", fontSize: 13, lineHeight: 1.35, fill: NOTE_INK, wrapping: "word"
                });
                group.add(hrect);
                group.add(htitle);
                group.add(htext);
                group._apply = function (d) {
                    hrect.size({ width: d.w, height: d.h });
                    hrect.fill(d.data.color || "#e8dfef");
                    htitle.width(d.w - 20);
                    htitle.text("❖ " + (d.data.title || "Раздатка"));
                    htext.size({ width: d.w - 20, height: d.h - 36 });
                    htext.text(d.data.text || "");
                };
            } else if (dto.type === "text") {
                var label = new Konva.Text({
                    width: dto.w, padding: 4,
                    text: data.text || "Текст", fontSize: data.fontSize || 16,
                    fill: data.color || "#e8e2d6", wrapping: "word"
                });
                group.add(label);
                group._apply = function (d) {
                    label.width(d.w);
                    label.fontSize(d.data.fontSize || 16);
                    label.fill(d.data.color || "#e8e2d6");
                    label.text(d.data.text || "Текст");
                };
            } else if (dto.type === "image") {
                var ph = new Konva.Rect({ width: dto.w, height: dto.h, fill: "#221d16", stroke: "rgba(156,143,125,0.4)", strokeWidth: 1, cornerRadius: 4 });
                var pht = new Konva.Text({ width: dto.w, height: dto.h, align: "center", verticalAlign: "middle", text: "…", fill: CONN_COLOR, fontSize: 18 });
                var img = new Konva.Image({ width: dto.w, height: dto.h, visible: false });
                group.add(ph);
                group.add(pht);
                group.add(img);
                group._img = img; group._ph = ph; group._pht = pht;
                if (dto._url) loadInto(group, dto._url);
                group._apply = function (d) {
                    img.size({ width: d.w, height: d.h });
                    ph.size({ width: d.w, height: d.h });
                    pht.size({ width: d.w, height: d.h });
                    if (d._url) loadInto(group, d._url);
                };
            } else if (dto.type === "token") {
                var size = clamp(Math.min(dto.w, dto.h), 28, 200);
                var circle = new Konva.Group({
                    width: size, height: size,
                    clipFunc: function (ctx) { clipCircle(ctx, size); }
                });
                var bg = new Konva.Rect({ width: size, height: size, fill: data.color || "#5b4a3a" });
                var timg = new Konva.Image({ width: size, height: size, visible: false });
                var ini = new Konva.Text({
                    width: size, height: size, align: "center", verticalAlign: "middle",
                    text: initialsOf(data.title || ""), fill: "#f0e8da", fontSize: size * 0.34, fontStyle: "bold"
                });
                circle.add(bg);
                circle.add(timg);
                circle.add(ini);
                var ring = new Konva.Circle({ x: size / 2, y: size / 2, radius: size / 2, stroke: data.stroke || ACCENT, strokeWidth: 2.5 });
                var tlabel = new Konva.Text({
                    y: size + 3, width: Math.max(size, 90), x: (size - Math.max(size, 90)) / 2,
                    text: data.title || "", fontSize: 11, align: "center", fill: "#e8e2d6",
                    shadowColor: "rgba(0,0,0,0.8)", shadowBlur: 2, shadowOpacity: 0.9
                });
                group.add(circle);
                group.add(ring);
                group.add(tlabel);
                group._img = timg; group._ini = ini; group._ring = ring; group._circle = circle; group._tlabel = tlabel;
                if (dto._url) loadInto(group, dto._url);
                group._apply = function (d) {
                    var s2 = clamp(Math.min(d.w, d.h), 28, 200);
                    circle.width(s2);
                    circle.height(s2);
                    circle.clipFunc(function (ctx) { clipCircle(ctx, s2); });
                    bg.size({ width: s2, height: s2 });
                    timg.size({ width: s2, height: s2 });
                    ini.size({ width: s2, height: s2 });
                    ini.fontSize(s2 * 0.34);
                    ring.x(s2 / 2);
                    ring.y(s2 / 2);
                    ring.radius(s2 / 2);
                    ring.stroke(d.data.stroke || ACCENT);
                    tlabel.y(s2 + 3);
                    tlabel.text(d.data.title || "");
                    if (d._url) loadInto(group, d._url);
                };
            } else if (dto.type === "shape") {
                var kind = data.shape || "rect";
                var node;
                if (kind === "line" || kind === "arrow") {
                    node = kind === "arrow"
                        ? new Konva.Arrow({
                            points: linePoints(data, dto),
                            stroke: data.stroke || ACCENT, fill: data.stroke || ACCENT,
                            strokeWidth: data.strokeWidth || 2, pointerLength: 9, pointerWidth: 7, lineCap: "round"
                        })
                        : new Konva.Line({
                            points: linePoints(data, dto),
                            stroke: data.stroke || ACCENT,
                            strokeWidth: data.strokeWidth || 2, lineCap: "round"
                        });
                } else if (kind === "circle") {
                    node = new Konva.Ellipse({
                        x: dto.w / 2, y: dto.h / 2, radiusX: dto.w / 2, radiusY: dto.h / 2,
                        fill: data.color || "rgba(179,84,46,0.10)",
                        stroke: data.stroke || ACCENT, strokeWidth: data.strokeWidth || 2
                    });
                } else {
                    node = new Konva.Rect({
                        width: dto.w, height: dto.h, cornerRadius: 2,
                        fill: data.color || "rgba(179,84,46,0.10)",
                        stroke: data.stroke || ACCENT, strokeWidth: data.strokeWidth || 2
                    });
                }
                group.add(node);
                group._shapeNode = node;
                group._apply = function (d) {
                    var k = d.data.shape || "rect";
                    if (k === "line" || k === "arrow") {
                        node.points(linePoints(d.data, d));
                        node.stroke(d.data.stroke || ACCENT);
                        if (k === "arrow") node.fill(d.data.stroke || ACCENT);
                    } else if (k === "circle") {
                        node.x(d.w / 2);
                        node.y(d.h / 2);
                        node.radiusX(d.w / 2);
                        node.radiusY(d.h / 2);
                    } else {
                        node.size({ width: d.w, height: d.h });
                    }
                    node.strokeWidth(d.data.strokeWidth || 2);
                    node.stroke(d.data.stroke || ACCENT);
                    if (k !== "line") node.fill(d.data.color || "rgba(179,84,46,0.10)");
                };
            }

            return group;
        }

        function clipCircle(ctx, size) {
            ctx.beginPath();
            ctx.arc(size / 2, size / 2, size / 2, 0, Math.PI * 2, false);
            ctx.clip();
        }

        function linePoints(data, dto) {
            if (data.points && data.points.length >= 4) {
                return [data.points[0] - dto.x, data.points[1] - dto.y, data.points[2] - dto.x, data.points[3] - dto.y];
            }
            return [0, 0, dto.w, dto.h];
        }

        function loadInto(group, url) {
            getImage(url, function (html, ok) {
                if (destroyed || !group.getLayer()) return;
                if (ok && group._img) {
                    group._img.image(html);
                    group._img.visible(true);
                    if (group._ph) { group._ph.visible(false); group._pht.visible(false); }
                    if (group._ini) group._ini.visible(false);
                }
                mainLayer.batchDraw();
            });
        }

        // ── Связи (ТЗ п. 4.3: линии между объектами с подписью) ──

        function connectionNode(dto) {
            var g = new Konva.Group({ id: dto.id });
            var line = new Konva.Arrow({
                stroke: (dto.data && dto.data.stroke) || CONN_COLOR,
                fill: (dto.data && dto.data.stroke) || CONN_COLOR,
                strokeWidth: 1.6, pointerLength: 8, pointerWidth: 6,
                hitStrokeWidth: 14, lineCap: "round"
            });
            var caption = new Konva.Text({
                fontSize: 11, fill: "#d8d0c0",
                shadowColor: "rgba(0,0,0,0.85)", shadowBlur: 3, shadowOpacity: 1
            });
            g.add(line);
            g.add(caption);
            g._line = line;
            g._caption = caption;
            g._applyConn = function (d) {
                line.stroke((d.data && d.data.stroke) || CONN_COLOR);
                line.fill((d.data && d.data.stroke) || CONN_COLOR);
                caption.text((d.data && d.data.text) || "");
                updateConnectionGeometry(d.id);
            };
            return g;
        }

        function updateConnectionGeometry(connId) {
            var entry = objects[connId];
            if (!entry || entry.dto.type !== "connection") return;
            var from = objects[entry.dto.data.fromId];
            var to = objects[entry.dto.data.toId];
            var node = entry.node;
            if (!from || !to) { node.visible(false); return; }
            node.visible(true);
            var a = centerOf(from.dto), b = centerOf(to.dto);
            a = edgePoint(a, b, from.dto);
            b = edgePoint(b, a, to.dto);
            node._line.points([a.x, a.y, b.x, b.y]);
            node._caption.text(entry.dto.data.text || "");
            node._caption.x((a.x + b.x) / 2);
            node._caption.y((a.y + b.y) / 2 - 14);
            node._caption.offsetX(node._caption.width() / 2);
            connLayer.batchDraw();
        }

        function centerOf(dto) { return { x: dto.x + dto.w / 2, y: dto.y + dto.h / 2 }; }

        function edgePoint(from, to, targetDto) {
            var dx = to.x - from.x, dy = to.y - from.y;
            if (dx === 0 && dy === 0) return from;
            var sx = dx !== 0 ? (targetDto.w / 2) / Math.abs(dx) : Infinity;
            var sy = dy !== 0 ? (targetDto.h / 2) / Math.abs(dy) : Infinity;
            var t = Math.min(sx, sy);
            return { x: from.x + dx * t, y: from.y + dy * t };
        }

        function updateConnectionsFor(ids) {
            var affected = {};
            ids.forEach(function (id) { affected[id] = true; });
            for (var key in objects) {
                var dto = objects[key].dto;
                if (dto.type !== "connection") continue;
                if (affected[dto.id] || affected[dto.data.fromId] || affected[dto.data.toId]) {
                    updateConnectionGeometry(dto.id);
                }
            }
        }

        // ── Порядок по Z ──

        function restack() {
            var list = [];
            for (var key in objects) if (objects[key].dto.type !== "connection") list.push(objects[key]);
            list.sort(function (a, b) { return a.dto.z - b.dto.z; });
            list.forEach(function (e, i) { e.node.setZIndex(i); });
        }

        function maxZ() {
            var m = 0;
            for (var key in objects) m = Math.max(m, objects[key].dto.z);
            return m;
        }

        // ── Пустота доски: движок следит за переходом 0 ↔ N и сообщает в Blazor ──

        var lastEmptyState = null;
        function notifyEmpty() {
            var any = false;
            for (var key in objects) { any = true; break; }
            var empty = !any;
            if (empty !== lastEmptyState) {
                lastEmptyState = empty;
                safeInvoke("OnBoardEmpty", empty);
            }
        }

        // ── Вставка/обновление ──

        function upsert(dto) {
            var existing = objects[dto.id];
            if (existing) {
                existing.dto = dto;
                if (dto.type === "connection") existing.node._applyConn(dto);
                else {
                    if (!draggingIds[dto.id]) existing.node.position({ x: dto.x, y: dto.y });
                    existing.node.width(dto.w);
                    existing.node.height(dto.h);
                    if (existing.node._apply) existing.node._apply(dto);
                }
                refreshNodeState(dto.id);
                mainLayer.batchDraw();
                updateConnectionsFor([dto.id]);
                scheduleMinimap();
                return existing.node;
            }

            var node = dto.type === "connection" ? connectionNode(dto) : buildNode(dto);
            node.width(dto.w);
            node.height(dto.h);
            attachNodeEvents(node);
            objects[dto.id] = { dto: dto, node: node };

            if (dto.type === "connection") {
                connLayer.add(node);
                updateConnectionGeometry(dto.id);
            } else {
                mainLayer.add(node);
                restack();
            }

            refreshNodeState(dto.id);
            mainLayer.batchDraw();
            scheduleMinimap();
            notifyEmpty();
            return node;
        }

        function remove(ids) {
            var removed = [];
            ids.forEach(function (id) {
                var entry = objects[id];
                if (!entry) return;
                var si = selection.indexOf(id);
                if (si !== -1) selection.splice(si, 1);
                entry.node.destroy();
                delete objects[id];
                removed.push(id);
            });
            setSelection(selection.slice());
            updateConnectionsFor(removed);
            mainLayer.batchDraw();
            connLayer.batchDraw();
            scheduleMinimap();
            if (removed.length > 0) notifyEmpty();
        }

        function refreshNodeState(id) {
            var entry = objects[id];
            if (!entry || entry.dto.type === "connection") return;
            entry.node.draggable(nodeMovable(entry.dto) && tool === "select");
            entry.node.opacity(entry.dto.visibleToPlayers === false && canManage() ? 0.75 : 1);
            // Бейджи состояния (замок / «скрыто от игроков») — векторные, не зависят от шрифтов эмодзи.
            var want = [];
            if (entry.dto.locked) want.push("lock");
            if (entry.dto.visibleToPlayers === false && canManage()) want.push("hidden");
            var key = want.join(",");
            if (entry.node._badgeKey !== key) {
                entry.node._badgeKey = key;
                if (entry.node._badges) { entry.node._badges.destroy(); entry.node._badges = null; }
                if (want.length > 0) {
                    var pill = new Konva.Group({ x: -3, y: -26, listening: false });
                    pill.add(new Konva.Rect({
                        width: want.length * 20 + 7, height: 19, cornerRadius: 9.5,
                        fill: "rgba(12,10,8,0.78)", stroke: "rgba(224,185,115,0.35)", strokeWidth: 1
                    }));
                    want.forEach(function (kind, i) { pill.add(badgeIcon(kind, 10 + i * 20)); });
                    entry.node.add(pill);
                    entry.node._badges = pill;
                }
            }
        }

        function badgeIcon(kind, cx) {
            var g = new Konva.Group({ x: cx, y: 9.5, listening: false });
            if (kind === "lock") {
                // скоба + корпус: кольцо наполовину скрыто корпусом — читается как замок
                g.add(new Konva.Circle({ x: 0, y: -2, radius: 2.7, stroke: "#e0b973", strokeWidth: 1.3 }));
                g.add(new Konva.Rect({ x: -3.5, y: -2, width: 7, height: 6.2, cornerRadius: 1.4, fill: "#e0b973" }));
            } else { // «скрыто от игроков»: перечёркнутый глаз
                g.add(new Konva.Ellipse({ x: 0, y: 0.4, radiusX: 4.8, radiusY: 3, stroke: "#cf9455", strokeWidth: 1.2 }));
                g.add(new Konva.Circle({ x: 0, y: 0.4, radius: 1.2, fill: "#cf9455" }));
                g.add(new Konva.Line({ points: [-6.2, 5.2, 6.2, -4.4], stroke: "#cf9455", strokeWidth: 1.4, lineCap: "round" }));
            }
            return g;
        }

        function refreshAllNodeStates() {
            for (var key in objects) refreshNodeState(key);
            mainLayer.batchDraw();
        }

        // ── Выделение (ТЗ п. 4.3: рамка / Shift+клик) ──

        function setSelection(ids, notify) {
            selection = (ids || []).filter(function (id) { return objects[id]; });
            var nodes = [];
            selection.forEach(function (id) {
                var e = objects[id];
                if (e.dto.type !== "connection" && nodeMovable(e.dto)) nodes.push(e.node);
            });
            transformer.nodes(nodes);
            if (nodes.length === 0) transformer.hide(); else transformer.show();
            uiLayer.batchDraw();
            updateHudSelection();
            if (notify !== false) safeInvoke("OnSelectionChanged", selection.slice());
        }

        function selectAll() {
            setSelection(Object.keys(objects).filter(function (id) {
                var d = objects[id].dto;
                return d.type !== "connection" && nodeMovable(d);
            }));
        }

        // ── События узлов ──

        function attachNodeEvents(node) {
            node.on("mousedown touchstart", function (e) {
                var id = node.id();
                var entry = objects[id];
                if (!entry) return;

                if (tool !== "select") {
                    if (tool === "eraser") { deleteObjects([id]); }
                    else if (tool === "connect") { handleConnectClick(id); }
                    return;
                }

                if (e.evt.shiftKey) {
                    if (selection.indexOf(id) === -1) setSelection(selection.concat([id]));
                    else setSelection(selection.filter(function (sid) { return sid !== id; }));
                } else if (selection.indexOf(id) === -1) {
                    setSelection([id]);
                }
            });

            node.on("dragstart", function () {
                var id = node.id();
                var entry = objects[id];
                if (!entry || !nodeMovable(entry.dto)) { node.stopDrag(); return; }
                draggingIds[id] = true;
                dragStarts[id] = { x: node.x(), y: node.y(), state: stateOf(id) };
                selection.forEach(function (sid) {
                    if (sid === id) return;
                    var other = objects[sid];
                    if (other && other.dto.type !== "connection" && nodeMovable(other.dto)) {
                        draggingIds[sid] = true;
                        dragStarts[sid] = { x: other.node.x(), y: other.node.y(), state: stateOf(sid) };
                        other.node.startDrag();
                    }
                });
            });

            node.on("dragmove", function () {
                var id = node.id();
                var start = dragStarts[id];
                if (!start) return;
                var dx = node.x() - start.x;
                var dy = node.y() - start.y;
                selection.forEach(function (sid) {
                    if (sid === id || !draggingIds[sid]) return;
                    var other = objects[sid];
                    if (other) other.node.position({ x: dragStarts[sid].x + dx, y: dragStarts[sid].y + dy });
                });
                updateConnectionsFor(selection.slice());
                schedulePreview();
            });

            node.on("dragend", function () {
                var id = node.id();
                var start = dragStarts[id];
                var movedIds = Object.keys(draggingIds);
                if (!start || movedIds.length === 0) { draggingIds = {}; dragStarts = {}; return; }
                var dx = node.x() - start.x;
                var dy = node.y() - start.y;

                pushHistory(
                    movedIds.map(function (sid) { return { id: sid, state: dragStarts[sid] ? dragStarts[sid].state : null }; }),
                    snapEntries(movedIds));

                draggingIds = {};
                dragStarts = {};
                safeInvoke("OnMove", { ids: movedIds, dx: dx, dy: dy });
            });

            node.on("transformend", function () {
                var id = node.id();
                var entry = objects[id];
                if (!entry) return;
                var before = stateOf(id);
                entry.dto.x = Math.round(node.x());
                entry.dto.y = Math.round(node.y());
                entry.dto.w = clamp(Math.round(node.width() * node.scaleX()), 16, 8192);
                entry.dto.h = clamp(Math.round(node.height() * node.scaleY()), 16, 8192);
                node.scale({ x: 1, y: 1 });
                node.width(entry.dto.w);
                node.height(entry.dto.h);
                if (entry.node._apply) entry.node._apply(entry.dto);
                pushHistory([{ id: id, state: before }], [{ id: id, state: stateOf(id) }]);
                safeInvoke("OnUpdate", { id: id, x: entry.dto.x, y: entry.dto.y, w: entry.dto.w, h: entry.dto.h });
                updateConnectionsFor([id]);
                mainLayer.batchDraw();
                scheduleMinimap();
            });

            node.on("dblclick dbltap", function () {
                var entry = objects[node.id()];
                if (!entry) return;
                var d = entry.dto;
                if (d.type === "token" && d.data && d.data.actorId) {
                    safeInvoke("OnTokenOpen", String(d.data.actorId)); // двойной клик → карточка (ТЗ п. 4.3)
                    return;
                }
                if (nodeTextEditable(d)) startEdit(d.id);
            });

            node.on("contextmenu", function (e) {
                e.evt.preventDefault();
                e.evt.stopPropagation();
                var id = node.id();
                if (selection.indexOf(id) === -1) setSelection([id]);
                var pos = stage.getPointerPosition();
                safeInvoke("OnContextMenu", {
                    x: pos ? pos.x : 0, y: pos ? pos.y : 0,
                    vw: stage.width(), vh: stage.height(),
                    ids: selection.slice(),
                    info: selection.map(function (sid) {
                        var d = objects[sid].dto;
                        return { id: sid, type: d.type, author: d.author || "", locked: d.locked, visible: d.visibleToPlayers };
                    })
                });
            });
        }

        // ── Эфемерные кадры: превью перетаскивания и курсор (ТЗ п. 6) ──

        function schedulePreview() {
            pendingPreview = {
                items: selection.map(function (id) {
                    var e = objects[id];
                    return e ? { id: id, x: e.node.x(), y: e.node.y(), w: e.dto.w, h: e.dto.h } : null;
                }).filter(Boolean),
                selectedIds: selection.slice()
            };
            if (previewTimer) return;
            var wait = Math.max(0, PREVIEW_INTERVAL - (Date.now() - lastPreviewSent));
            previewTimer = setTimeout(function () {
                previewTimer = null;
                lastPreviewSent = Date.now();
                if (pendingPreview && pendingPreview.items.length > 0) safeInvoke("OnPreview", pendingPreview);
                pendingPreview = null;
            }, wait);
        }

        function queueCursor(wx, wy) {
            pendingCursor = { x: wx, y: wy, selectedIds: selection.slice() };
            if (cursorTimer) return;
            cursorTimer = setTimeout(function () {
                cursorTimer = null;
                if (pendingCursor) safeInvoke("OnCursor", pendingCursor);
                pendingCursor = null;
            }, CURSOR_INTERVAL);
        }

        // ── Курсоры участников и подсветка их выделения (ТЗ п. 4.3) ──

        var cursorOverlay = document.createElement("div");
        cursorOverlay.className = "canvas-cursor-overlay";
        host.appendChild(cursorOverlay);

        // ── HUD: инструмент · координаты · выделение (обновляется из JS, без рендеров Blazor) ──

        var hud = document.createElement("div");
        hud.className = "canvas-hud";
        hud.innerHTML = '<span class="hud-tool"></span><span class="hud-sep"></span><span class="hud-pos">–</span><span class="hud-sel-sep"></span><span class="hud-sel"></span>';
        host.appendChild(hud);
        var hudToolEl = hud.querySelector(".hud-tool");
        var hudPosEl = hud.querySelector(".hud-pos");
        var hudSelEl = hud.querySelector(".hud-sel");
        var hudSelSepEl = hud.querySelector(".hud-sel-sep");

        function updateHudTool() {
            hudToolEl.textContent = TOOL_LABELS[tool] || tool;
        }

        function updateHudSelection() {
            var any = selection.length > 0;
            hudSelEl.textContent = any ? "Выделено: " + selection.length : "";
            hudSelEl.style.display = any ? "" : "none";
            hudSelSepEl.style.display = any ? "" : "none";
        }

        function updateHudPos(wx, wy) {
            hudPosEl.textContent = wx === null ? "–" : Math.round(wx) + ", " + Math.round(wy);
        }

        updateHudTool();

        function showCursor(userId, name, x, y, selectedIds) {
            var cur = remoteCursors[userId];
            if (!cur) {
                var color = userColor(userId);
                var el = document.createElement("div");
                el.className = "remote-cursor";
                el.style.setProperty("--uc", color);
                var arrow = document.createElement("span");
                arrow.className = "remote-cursor-arrow";
                arrow.innerHTML = CURSOR_SVG;
                var label = document.createElement("span");
                label.className = "remote-cursor-label";
                el.appendChild(arrow);
                el.appendChild(label);
                cursorOverlay.appendChild(el);
                cur = { el: el, label: label, x: x, y: y };
                remoteCursors[userId] = cur;
            }
            cur.x = x; cur.y = y;
            cur.label.textContent = name;
            remoteSelection[userId] = selectedIds || [];
            updateRemoteCursorDom();
            drawRemoteSelection();
        }

        function hideCursor(userId) {
            var cur = remoteCursors[userId];
            if (cur) { cur.el.remove(); delete remoteCursors[userId]; }
            delete remoteSelection[userId];
            drawRemoteSelection();
        }

        function updateRemoteCursorDom() {
            for (var uid in remoteCursors) {
                var cur = remoteCursors[uid];
                var p = worldToScreen(cur.x, cur.y);
                cur.el.style.transform = "translate(" + Math.round(p.x) + "px," + Math.round(p.y) + "px)";
                var visible = p.x > -60 && p.y > -40 && p.x < stage.width() + 40 && p.y < stage.height() + 20;
                cur.el.style.display = visible ? "flex" : "none";
            }
        }

        function drawRemoteSelection() {
            remoteSelNodes.forEach(function (n) { n.destroy(); });
            remoteSelNodes = [];
            for (var uid in remoteSelection) {
                var color = userColor(uid);
                remoteSelection[uid].forEach(function (id) {
                    var e = objects[id];
                    if (!e || e.dto.type === "connection") return;
                    var rect = new Konva.Rect({
                        x: e.dto.x - 3, y: e.dto.y - 3, width: e.dto.w + 6, height: e.dto.h + 6,
                        cornerRadius: 5, stroke: color, strokeWidth: 1.4, dash: [5, 4],
                        listening: false, opacity: 0.85
                    });
                    uiLayer.add(rect);
                    remoteSelNodes.push(rect);
                });
            }
            uiLayer.batchDraw();
        }

        function applyPreview(preview) {
            if (!preview || !preview.items) return;
            preview.items.forEach(function (item) {
                var e = objects[item.id];
                if (!e) return;
                e.node.position({ x: item.x, y: item.y });
                var resized = e.dto.w !== item.w || e.dto.h !== item.h;
                e.dto.x = item.x; e.dto.y = item.y;
                if (resized) {
                    e.dto.w = item.w; e.dto.h = item.h;
                    e.node.width(item.w); e.node.height(item.h);
                    if (e.node._apply) e.node._apply(e.dto);
                }
            });
            updateConnectionsFor(preview.items.map(function (i) { return i.id; }));
            mainLayer.batchDraw();
        }

        // ── Инструменты ──

        function setTool(next) {
            tool = next || "select";
            if (tool !== "connect") cancelConnect();
            refreshAllNodeStates();
            hideToolHighlight();
            var cursor = "default";
            if (tool === "hand") cursor = "grab";
            else if (tool !== "select") cursor = "crosshair"; // и ластик, и рисующие — прицел
            host.style.cursor = cursor;
            stage.container().style.cursor = cursor;
            updateHudTool();
            safeInvoke("OnToolChanged", tool); // подсветка активной кнопки в Blazor
        }

        // ── Подсветка объекта под ластиком/инструментом связи (аффорданс) ──

        var toolHighlight = new Konva.Rect({
            stroke: "#b25b4c", strokeWidth: 1.6, dash: [5, 4],
            cornerRadius: 4, visible: false, listening: false,
            fill: "rgba(178,91,76,0.07)"
        });
        uiLayer.add(toolHighlight);

        function hideToolHighlight() {
            toolHighlight.visible(false);
            uiLayer.batchDraw();
        }

        function updateToolHighlight() {
            if (tool !== "eraser" && tool !== "connect") { hideToolHighlight(); return; }
            var pos = stage.getPointerPosition();
            var inter = pos ? stage.getIntersection(pos) : null;
            var entry = null;
            while (inter) {
                var pid = inter.id ? inter.id() : null;
                if (pid && objects[pid]) { entry = objects[pid]; break; }
                inter = inter.getParent();
            }
            if (!entry || entry.dto.type === "connection") { hideToolHighlight(); return; }
            var d = entry.dto;
            toolHighlight.visible(true);
            toolHighlight.stroke(tool === "eraser" ? "#b25b4c" : "#8fae74");
            toolHighlight.fill(tool === "eraser" ? "rgba(178,91,76,0.07)" : "rgba(143,174,116,0.07)");
            toolHighlight.x(d.x - 3);
            toolHighlight.y(d.y - 3);
            toolHighlight.width(Math.max(10, d.w) + 6);
            toolHighlight.height(Math.max(10, d.h) + 6);
            uiLayer.batchDraw();
        }

        function cancelConnect() {
            connectFrom = null;
            if (connectLine) { connectLine.destroy(); connectLine = null; connLayer.batchDraw(); }
        }

        function handleConnectClick(id) {
            var entry = objects[id];
            if (!entry || entry.dto.type === "connection") { cancelConnect(); return; }
            if (!connectFrom) { connectFrom = id; return; }
            if (connectFrom === id) { cancelConnect(); return; }
            var fromId = connectFrom;
            cancelConnect();
            createConnection(fromId, id, "");
            setTool("select");
        }

        // ── Фоновые события stage ──

        stage.on("mousedown touchstart", function (e) {
            if (e.target !== stage) return;
            var pos = stage.getPointerPosition();
            if (!pos) return;

            if (spaceDown || tool === "hand" || e.evt.button === 1) {
                panning = { sx: pos.x, sy: pos.y, vx: view.x, vy: view.y };
                stage.container().style.cursor = "grabbing";
                e.evt.preventDefault();
                return;
            }

            var world = screenToWorld(pos.x, pos.y);

            if (tool === "select") {
                marquee = { x1: world.x, y1: world.y, x2: world.x, y2: world.y };
                marquee.rect = new Konva.Rect({
                    x: world.x, y: world.y, width: 0, height: 0,
                    stroke: ACCENT, strokeWidth: 1, dash: [4, 4],
                    fill: "rgba(179,84,46,0.06)", listening: false
                });
                uiLayer.add(marquee.rect);
                uiLayer.batchDraw();
            } else if (tool === "note" || tool === "text" || tool === "handout") {
                createTextual(tool, world.x, world.y);
            } else if (tool === "token") {
                var p = stage.getPointerPosition();
                safeInvoke("OnPlaceToken", { x: Math.round(world.x), y: Math.round(world.y), sx: p ? p.x : 0, sy: p ? p.y : 0, vw: stage.width(), vh: stage.height() });
                setTool("select");
            } else if (tool.indexOf("shape-") === 0) {
                beginShapeDraft(tool.substring(6), world.x, world.y);
            }
        });

        stage.on("mousemove touchmove", function () {
            var pos = stage.getPointerPosition();
            if (!pos) return;
            var world = screenToWorld(pos.x, pos.y);

            if (panning) {
                view.x = panning.vx + (pos.x - panning.sx);
                view.y = panning.vy + (pos.y - panning.sy);
                applyView();
                return;
            }

            if (marquee) {
                marquee.x2 = world.x;
                marquee.y2 = world.y;
                marquee.rect.x(Math.min(marquee.x1, marquee.x2));
                marquee.rect.y(Math.min(marquee.y1, marquee.y2));
                marquee.rect.width(Math.abs(marquee.x2 - marquee.x1));
                marquee.rect.height(Math.abs(marquee.y2 - marquee.y1));
                uiLayer.batchDraw();
                return;
            }

            if (connectFrom) {
                var from = objects[connectFrom];
                if (from) {
                    var a = centerOf(from.dto);
                    if (!connectLine) {
                        connectLine = new Konva.Arrow({
                            points: [a.x, a.y, world.x, world.y],
                            stroke: CONN_COLOR, fill: CONN_COLOR,
                            strokeWidth: 1.6, pointerLength: 8, pointerWidth: 6, dash: [6, 4], listening: false
                        });
                        connLayer.add(connectLine);
                    }
                    connectLine.points([a.x, a.y, world.x, world.y]);
                    connLayer.batchDraw();
                }
            }

            if (shapeDraft) updateShapeDraft(world.x, world.y);

            updateToolHighlight();
            updateHudPos(world.x, world.y);
            queueCursor(world.x, world.y);
        });

        stage.on("mouseup touchend", function () {
            if (panning) {
                panning = null;
                stage.container().style.cursor = tool === "hand" ? "grab" : "default";
                return;
            }

            if (marquee) {
                var x1 = Math.min(marquee.x1, marquee.x2), y1 = Math.min(marquee.y1, marquee.y2);
                var x2 = Math.max(marquee.x1, marquee.x2), y2 = Math.max(marquee.y1, marquee.y2);
                marquee.rect.destroy();
                marquee = null;
                var hit = [];
                for (var key in objects) {
                    var d = objects[key].dto;
                    if (d.type === "connection") continue;
                    if (d.x + d.w >= x1 && d.x <= x2 && d.y + d.h >= y1 && d.y <= y2) hit.push(d.id);
                }
                uiLayer.batchDraw();
                var combined = marqueeBase.slice();
                hit.forEach(function (id) { if (combined.indexOf(id) === -1) combined.push(id); });
                setSelection(combined);
            }

            if (shapeDraft) finishShapeDraft();
        });

        stage.on("mousedown", function (e) {
            if (e.target !== stage) { marqueeBase = []; return; }
            if (tool === "select") marqueeBase = e.evt.shiftKey ? selection.slice() : [];
        });

        stage.on("wheel", function (e) {
            e.evt.preventDefault();
            var pos = stage.getPointerPosition();
            if (!pos) return;
            if (e.evt.shiftKey) {
                view.x -= (e.evt.deltaX || e.evt.deltaY); // прокрутка без зума — горизонтально
                applyView();
            } else {
                zoomAt(pos.x, pos.y, e.evt.deltaY < 0 ? 1.1 : 1 / 1.1); // zoom колесом (ТЗ п. 4.3)
            }
        });

        stage.on("contextmenu", function (e) {
            if (e.target !== stage) return;
            e.evt.preventDefault();
            // Правый клик по пустому месту — меню холста (вставка/отмена),
            // а не меню случайно оставшегося выделения.
            if (selection.length > 0) setSelection([]);
            var pos = stage.getPointerPosition();
            safeInvoke("OnContextMenu", { x: pos ? pos.x : 0, y: pos ? pos.y : 0, vw: stage.width(), vh: stage.height(), ids: [], info: [] });
        });

        // Двойной клик по пустому месту — быстрая заметка (как в Figma/Owlbear)
        stage.on("dblclick dbltap", function (e) {
            if (e.target !== stage || !canCreate()) return;
            var pos = stage.getPointerPosition();
            if (!pos) return;
            var world = screenToWorld(pos.x, pos.y);
            createTextual("note", world.x, world.y);
        });

        // ── Заметки / текст / раздатки ──

        function createTextual(kind, x, y) {
            var w = kind === "text" ? 200 : 200;
            var h = kind === "text" ? 30 : 120;
            var data = kind === "note" ? { text: "", color: NOTE_FILL }
                : kind === "handout" ? { text: "", title: "Раздатка" }
                : { text: "Текст", fontSize: 16 };

            var dto = {
                id: uuid(), type: kind,
                x: Math.round(x - w / 2), y: Math.round(y - h / 2),
                w: w, h: h, z: maxZ() + 1,
                visibleToPlayers: kind === "handout" || !canManage(),
                locked: false, author: options.userName, createdBy: options.userId,
                data: data
            };
            upsert(dto);
            pushHistory([{ id: dto.id, state: null }], [{ id: dto.id, state: stateOf(dto.id) }]);
            safeInvoke("OnCreate", serializeDto(dto));
            setTool("select");
            setSelection([dto.id]);
            startEdit(dto.id);
        }

        function createConnection(fromId, toId, label) {
            var dto = {
                id: uuid(), type: "connection", x: 0, y: 0, w: 0, h: 0, z: 0,
                visibleToPlayers: canManage() ? false : true, locked: false,
                author: options.userName, createdBy: options.userId,
                data: { fromId: fromId, toId: toId, text: label || "", stroke: CONN_COLOR, strokeWidth: 2 }
            };
            upsert(dto);
            pushHistory([{ id: dto.id, state: null }], [{ id: dto.id, state: stateOf(dto.id) }]);
            safeInvoke("OnCreate", serializeDto(dto));
        }

        // ── Фигуры: тянем мышью (ТЗ п. 4.3) ──

        function beginShapeDraft(kind, x, y) {
            var data = {
                shape: kind,
                color: null,
                stroke: SHAPE_COLORS[Math.floor(Math.random() * SHAPE_COLORS.length)],
                strokeWidth: 2
            };
            var dto = {
                id: uuid(), type: "shape",
                x: x, y: y,
                w: kind === "line" || kind === "arrow" ? 8 : 40,
                h: kind === "line" || kind === "arrow" ? 8 : 40,
                z: maxZ() + 1, visibleToPlayers: false, locked: false,
                author: options.userName, createdBy: options.userId, data: data
            };
            if (kind === "line" || kind === "arrow") data.points = [x, y, x + 8, y + 8];
            shapeDraft = { dto: dto, x1: x, y1: y };
            upsert(dto);
        }

        function updateShapeDraft(x, y) {
            var d = shapeDraft;
            if (!d) return;
            var dto = d.dto;
            if (dto.data.shape === "line" || dto.data.shape === "arrow") {
                dto.data.points = [d.x1, d.y1, x, y];
                dto.w = Math.max(8, Math.abs(x - d.x1));
                dto.h = Math.max(8, Math.abs(y - d.y1));
                dto.x = Math.min(d.x1, x);
                dto.y = Math.min(d.y1, y);
            } else {
                dto.x = Math.min(d.x1, x);
                dto.y = Math.min(d.y1, y);
                dto.w = Math.max(16, Math.abs(x - d.x1));
                dto.h = Math.max(16, Math.abs(y - d.y1));
            }
            var entry = objects[dto.id];
            if (!entry) return;
            entry.node.position({ x: dto.x, y: dto.y });
            entry.node.width(dto.w);
            entry.node.height(dto.h);
            if (entry.node._apply) entry.node._apply(dto);
            mainLayer.batchDraw();
        }

        function finishShapeDraft() {
            var d = shapeDraft;
            shapeDraft = null;
            if (!d) return;
            var entry = objects[d.dto.id];
            if (!entry) return;
            var dto = d.dto;
            if (dto.w < 16 && dto.h < 16) { // клик без протяжки — фигура по умолчанию
                if (dto.data.shape === "circle") { dto.w = 90; dto.h = 90; }
                else if (dto.data.shape === "line" || dto.data.shape === "arrow") {
                    dto.data.points = [d.x1, d.y1, d.x1 + 160, d.y1 + 60];
                    dto.w = 160; dto.h = 60;
                } else { dto.w = 120; dto.h = 80; }
                if (entry.node._apply) entry.node._apply(dto);
            }
            pushHistory([{ id: dto.id, state: null }], [{ id: dto.id, state: stateOf(dto.id) }]);
            safeInvoke("OnCreate", serializeDto(dto));
            setTool("select");
            setSelection([dto.id]);
            mainLayer.batchDraw();
        }

        // ── Инлайн-редактирование текста ──

        function startEdit(id) {
            var entry = objects[id];
            if (!entry || editors[id]) return;
            var d = entry.dto;

            var ta = document.createElement("textarea");
            ta.className = "canvas-inline-editor";
            ta.value = d.data.text || "";
            if (d.type === "text") {
                ta.style.fontSize = ((d.data.fontSize || 16) * view.scale) + "px";
                ta.style.background = "transparent";
                ta.style.color = "#e8e2d6";
            } else {
                ta.style.fontSize = (13 * view.scale) + "px";
                ta.style.background = d.data.color || (d.type === "handout" ? "#e8dfef" : NOTE_FILL);
                ta.style.color = NOTE_INK;
            }
            host.appendChild(ta);
            editors[id] = { ta: ta };
            positionEditor(id);
            ta.focus();
            ta.select();

            function commit() {
                var e2 = objects[id];
                var ed = editors[id];
                if (ed) { ed.ta.remove(); delete editors[id]; }
                if (!e2) return;
                var before = stateOf(id);
                e2.dto.data.text = ta.value;
                if (e2.dto.type === "handout") {
                    var firstLine = (ta.value || "").split("\n")[0].trim();
                    e2.dto.data.title = firstLine.length > 0 ? firstLine.substring(0, 64) : "Раздатка";
                }
                if (e2.node._apply) e2.node._apply(e2.dto);
                pushHistory([{ id: id, state: before }], [{ id: id, state: stateOf(id) }]);
                safeInvoke("OnUpdate", { id: id, data: e2.dto.data });
                mainLayer.batchDraw();
            }

            ta.addEventListener("blur", commit);
            ta.addEventListener("keydown", function (ev) {
                ev.stopPropagation();
                if (ev.key === "Escape") { ta.removeEventListener("blur", commit); var ed = editors[id]; if (ed) { ed.ta.remove(); delete editors[id]; } }
                if (ev.key === "Enter" && (ev.ctrlKey || ev.metaKey)) ta.blur();
            });
        }

        function positionEditor(id) {
            var ed = editors[id];
            if (!ed) return;
            var entry = objects[id];
            if (!entry) { ed.ta.remove(); delete editors[id]; return; }
            var p = worldToScreen(entry.dto.x, entry.dto.y);
            var w = Math.max(60, entry.dto.w * view.scale);
            var h = Math.max(24, entry.dto.h * view.scale);
            // Редактор не должен выезжать за пределы холста — иначе он уползает
            // под боковые панели рабочего пространства.
            ed.ta.style.left = clamp(p.x, 0, Math.max(0, host.clientWidth - w)) + "px";
            ed.ta.style.top = clamp(p.y, 0, Math.max(0, host.clientHeight - h)) + "px";
            ed.ta.style.width = w + "px";
            ed.ta.style.height = h + "px";
        }

        function updateEditorPositions() {
            for (var id in editors) positionEditor(id);
        }

        // ── Мини-карта (ТЗ п. 4.3, опционально) ──

        var minimapEl = document.createElement("canvas");
        minimapEl.className = "canvas-minimap";
        minimapEl.width = 168;
        minimapEl.height = 112;
        minimapEl.style.display = "none";
        host.appendChild(minimapEl);

        var minimapTimer = null;

        function scheduleMinimap() {
            if (!minimapVisible || minimapTimer) return;
            minimapTimer = setTimeout(function () { minimapTimer = null; drawMinimap(); }, 250);
        }

        function drawMinimap() {
            if (!minimapVisible) return;
            var ctx = minimapEl.getContext("2d");
            var W = minimapEl.width, H = minimapEl.height;
            ctx.clearRect(0, 0, W, H);
            ctx.fillStyle = "rgba(14,12,10,0.88)";
            ctx.fillRect(0, 0, W, H);

            var b = boundsOfAll();
            var scale = Math.min(W / (b.maxX - b.minX), H / (b.maxY - b.minY));
            var ox = (W - (b.maxX - b.minX) * scale) / 2;
            var oy = (H - (b.maxY - b.minY) * scale) / 2;

            for (var key in objects) {
                var d = objects[key].dto;
                if (d.type === "connection") continue;
                var px = ox + (d.x - b.minX) * scale;
                var py = oy + (d.y - b.minY) * scale;
                ctx.fillStyle = MINIMAP_COLORS[d.type] || "rgba(156,143,125,0.5)";
                if (d.type === "token") { // токены — кружочки, остальное — прямоугольники
                    ctx.beginPath();
                    ctx.arc(px + Math.max(1, d.w * scale / 2), py + Math.max(1, d.h * scale / 2), Math.max(1.6, d.w * scale / 2), 0, Math.PI * 2);
                    ctx.fill();
                } else {
                    ctx.fillRect(px, py, Math.max(2, d.w * scale), Math.max(2, d.h * scale));
                }
            }

            var vw = stage.width() / view.scale, vh = stage.height() / view.scale;
            var vx = -view.x / view.scale, vy = -view.y / view.scale;
            ctx.fillStyle = "rgba(179,84,46,0.10)";
            var rx = ox + (vx - b.minX) * scale, ry = oy + (vy - b.minY) * scale, rw = vw * scale, rh = vh * scale;
            ctx.fillRect(rx, ry, rw, rh);
            ctx.strokeStyle = ACCENT;
            ctx.lineWidth = 1.4;
            ctx.strokeRect(rx, ry, rw, rh);

            minimapMeta = { minX: b.minX, minY: b.minY, scale: scale, ox: ox, oy: oy };
        }

        function boundsOfAll() {
            var minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity, any = false;
            for (var key in objects) {
                var d = objects[key].dto;
                if (d.type === "connection") continue;
                any = true;
                minX = Math.min(minX, d.x);
                minY = Math.min(minY, d.y);
                maxX = Math.max(maxX, d.x + d.w);
                maxY = Math.max(maxY, d.y + d.h);
            }
            if (!any) {
                var vx = -view.x / view.scale, vy = -view.y / view.scale;
                return { minX: vx, minY: vy, maxX: vx + stage.width() / view.scale, maxY: vy + stage.height() / view.scale };
            }
            return { minX: minX - 120, minY: minY - 120, maxX: maxX + 120, maxY: maxY + 120 };
        }

        function minimapJump(e) {
            if (!minimapMeta) return;
            var rect = minimapEl.getBoundingClientRect();
            var wx = (e.clientX - rect.left - minimapMeta.ox) / minimapMeta.scale + minimapMeta.minX;
            var wy = (e.clientY - rect.top - minimapMeta.oy) / minimapMeta.scale + minimapMeta.minY;
            setView(-wx * view.scale + stage.width() / 2, -wy * view.scale + stage.height() / 2, view.scale);
        }

        minimapEl.addEventListener("mousedown", function (e) {
            e.stopPropagation();
            e.preventDefault();
            minimapJump(e);
            function onMove(ev) { minimapJump(ev); }
            function onUp() { window.removeEventListener("mousemove", onMove); window.removeEventListener("mouseup", onUp); }
            window.addEventListener("mousemove", onMove);
            window.addEventListener("mouseup", onUp);
        });

        function setMinimapVisible(visible) {
            minimapVisible = visible;
            minimapEl.style.display = visible ? "block" : "none";
            if (visible) drawMinimap();
        }

        // ── Камера: сохранение позиции (ТЗ п. 3.1) ──

        function scheduleCameraSave() {
            if (cameraSaveTimer) return;
            cameraSaveTimer = setTimeout(function () {
                cameraSaveTimer = null;
                safeInvoke("OnCamera", { x: Math.round(view.x), y: Math.round(view.y), scale: Math.round(view.scale * 1000) / 1000 });
            }, 500);
        }

        function fitToScreen() {
            var b = boundsOfAll();
            var bw = Math.max(1, b.maxX - b.minX), bh = Math.max(1, b.maxY - b.minY);
            var scale = clamp(Math.min(stage.width() / bw, stage.height() / bh), MIN_SCALE, 1.4);
            view.scale = scale;
            view.x = (stage.width() - bw * scale) / 2 - b.minX * scale;
            view.y = (stage.height() - bh * scale) / 2 - b.minY * scale;
            applyView();
        }

        // «100%»: сброс масштаба с сохранением центра экрана
        function resetZoom() {
            zoomAt(stage.width() / 2, stage.height() / 2, 1 / view.scale);
        }

        // ── Drag-n-drop изображений и буфер обмена (ТЗ п. 4.3) ──

        host.addEventListener("dragover", function (e) { e.preventDefault(); host.classList.add("drop-hover"); });
        host.addEventListener("dragleave", function () { host.classList.remove("drop-hover"); });
        host.addEventListener("drop", function (e) {
            e.preventDefault();
            host.classList.remove("drop-hover");
            var files = Array.prototype.slice.call(e.dataTransfer.files || []);
            if (files.length === 0) return;
            var pos = stage.getPointerPosition() || { x: stage.width() / 2, y: stage.height() / 2 };
            var world = screenToWorld(pos.x, pos.y);
            sendFiles(files, world.x, world.y);
        });

        window.addEventListener("paste", function (e) {
            var active = document.activeElement;
            if (active && active !== document.body && active.tagName !== "HTML" && !host.contains(active)) return;
            var items = e.clipboardData && e.clipboardData.items;
            if (!items) return;
            var files = [];
            for (var i = 0; i < items.length; i++) {
                if (items[i].kind === "file") {
                    var f = items[i].getAsFile();
                    if (f) files.push(f);
                }
            }
            if (files.length === 0) return;
            e.preventDefault();
            var world = screenToWorld(stage.width() / 2, stage.height() / 2);
            sendFiles(files, world.x, world.y);
        });

        function sendFiles(files, cx, cy) {
            var payload = [];
            var pending = files.length;
            files.forEach(function (file) {
                if (!/^image\//.test(file.type)) { pending--; return; }
                var reader = new FileReader();
                reader.onload = function () {
                    payload.push({ name: file.name, contentType: file.type, base64: String(reader.result).split(",")[1] || "" });
                    pending--;
                    if (pending <= 0 && payload.length > 0) {
                        safeInvoke("OnFilesDropped", { x: Math.round(cx), y: Math.round(cy), files: payload });
                    }
                };
                reader.onerror = function () { pending--; };
                reader.readAsDataURL(file);
            });
        }

        // ── Клавиатура (ТЗ п. 4.3: копирование, вставка, дублирование, удаление) ──

        function onKeyDown(e) {
            var t = e.target;
            if (t && (t.tagName === "INPUT" || t.tagName === "TEXTAREA" || t.isContentEditable)) return;

            if (e.code === "Space") { spaceDown = true; host.style.cursor = "grab"; e.preventDefault(); return; }

            var ctrl = e.ctrlKey || e.metaKey;
            var key = (e.key || "").toLowerCase();

            if (ctrl && key === "z" && !e.shiftKey) { undo(); e.preventDefault(); return; }
            if ((ctrl && key === "y") || (ctrl && e.shiftKey && key === "z")) { redo(); e.preventDefault(); return; }
            if (ctrl && key === "a") { selectAll(); e.preventDefault(); return; }
            if (ctrl && key === "c") { copySelection(); return; }
            if (ctrl && key === "v") { pasteClipboard(); return; }
            if (ctrl && key === "d") { duplicateSelection(); e.preventDefault(); return; }
            if (e.key === "Delete" || e.key === "Backspace") { deleteSelection(); e.preventDefault(); return; }
            if (e.key === "Escape") { setTool("select"); setSelection([]); cancelConnect(); safeInvoke("OnHotkey", "Escape"); return; }

            // Горячие клавиши инструментов — по e.code, работают в любой раскладке.
            if (!ctrl && !e.altKey) {
                if (TOOL_KEYS[e.code]) {
                    var t2 = TOOL_KEYS[e.code];
                    if (t2 === "select" || t2 === "hand" || canCreate()) { setTool(t2); e.preventDefault(); }
                    return;
                }
                if (e.code === "KeyG" || e.code === "KeyM" || e.code === "KeyI") {
                    safeInvoke("OnHotkey", e.code); // логика с правами — в Blazor
                    e.preventDefault();
                }
            }
        }

        // Клавиши по e.code: физическая клавиша = один и тот же инструмент в EN и RU раскладках.
        var TOOL_KEYS = {
            KeyV: "select", KeyH: "hand", KeyN: "note", KeyT: "text",
            KeyR: "shape-rect", KeyO: "shape-circle", KeyL: "shape-line",
            KeyA: "shape-arrow", KeyC: "connect", KeyE: "eraser", KeyP: "token"
        };

        function onKeyUp(e) {
            if (e.code === "Space") {
                spaceDown = false;
                host.style.cursor = tool === "hand" ? "grab" : "default";
            }
        }

        window.addEventListener("keydown", onKeyDown);
        window.addEventListener("keyup", onKeyUp);

        // ── Действия над выделением (контекстное меню, ТЗ п. 4.3) ──

        function copySelection() {
            clipboard = selection.filter(function (id) { return objects[id]; })
                .map(function (id) { return serializeDto(objects[id].dto); });
        }

        function pasteClipboard() {
            if (clipboard.length === 0) return;
            var created = [];
            clipboard.forEach(function (s) {
                if (s.type === "connection") return;
                var dto = JSON.parse(JSON.stringify(s));
                dto.id = uuid();
                dto.x += 24;
                dto.y += 24;
                dto.z = maxZ() + 1;
                dto.author = options.userName;
                dto.createdBy = options.userId;
                dto.visibleToPlayers = canManage() ? false : true;
                dto.locked = false;
                upsert(dto);
                pushHistory([{ id: dto.id, state: null }], [{ id: dto.id, state: stateOf(dto.id) }]);
                safeInvoke("OnCreate", serializeDto(dto));
                created.push(dto.id);
            });
            if (created.length > 0) setSelection(created);
        }

        function duplicateSelection() { copySelection(); pasteClipboard(); }

        function deleteObjects(ids) {
            ids = (ids || []).filter(function (id) { return objects[id]; });
            if (ids.length === 0) return;
            pushHistory(snapEntries(ids), ids.map(function (id) { return { id: id, state: null }; }));
            remove(ids);
            safeInvoke("OnDelete", ids);
        }

        function deleteSelection() { deleteObjects(selection.slice()); }

        function setLocked(id, locked) {
            var entry = objects[id];
            if (!entry || !canManage()) return;
            var before = stateOf(id);
            entry.dto.locked = locked;
            refreshNodeState(id);
            setSelection(selection.slice());
            pushHistory([{ id: id, state: before }], [{ id: id, state: stateOf(id) }]);
            safeInvoke("OnUpdate", { id: id, locked: locked });
            mainLayer.batchDraw();
        }

        function setVisible(id, visible) {
            var entry = objects[id];
            if (!entry || !canManage()) return;
            var before = stateOf(id);
            entry.dto.visibleToPlayers = visible;
            entry.node.opacity(visible ? 1 : 0.75);
            pushHistory([{ id: id, state: before }], [{ id: id, state: stateOf(id) }]);
            safeInvoke("OnUpdate", { id: id, visibleToPlayers: visible });
            mainLayer.batchDraw();
            scheduleMinimap();
        }

        function setColor(id, color) {
            var entry = objects[id];
            if (!entry) return;
            if (!canManage() && !isOwn(entry.dto)) return;
            var before = stateOf(id);
            entry.dto.data.color = color;
            if (entry.node._apply) entry.node._apply(entry.dto);
            pushHistory([{ id: id, state: before }], [{ id: id, state: stateOf(id) }]);
            safeInvoke("OnUpdate", { id: id, data: entry.dto.data });
            mainLayer.batchDraw();
        }

        function bringToFront(id) {
            var entry = objects[id];
            if (!entry) return;
            var before = stateOf(id);
            entry.dto.z = maxZ() + 1;
            entry.node.moveToTop();
            pushHistory([{ id: id, state: before }], [{ id: id, state: stateOf(id) }]);
            safeInvoke("OnUpdate", { id: id, z: entry.dto.z });
            mainLayer.batchDraw();
        }

        function sendToBack(id) {
            var entry = objects[id];
            if (!entry) return;
            var before = stateOf(id);
            var min = 0;
            for (var key in objects) {
                var d = objects[key].dto;
                if (d.type !== "connection" && d.id !== id) min = Math.min(min, d.z);
            }
            entry.dto.z = min - 1;
            restack();
            pushHistory([{ id: id, state: before }], [{ id: id, state: stateOf(id) }]);
            safeInvoke("OnUpdate", { id: id, z: entry.dto.z });
            mainLayer.batchDraw();
        }

        // ── Экспорт (ТЗ п. 3.9: PNG и JSON) ──

        function exportPng() {
            var tr = transformer.nodes();
            transformer.nodes([]);
            transformer.hide();
            drawRemoteSelection();
            var dataUrl = stage.toDataURL({ pixelRatio: 2 });
            transformer.nodes(tr);
            if (tr.length > 0) transformer.show();
            uiLayer.batchDraw();
            return dataUrl;
        }

        function exportJson() {
            var list = [];
            for (var key in objects) list.push(serializeDto(objects[key].dto));
            return { gridVisible: board.gridVisible, gridSize: board.gridSize, objects: list };
        }

        // ── Resize ──

        var resizeObserver = new ResizeObserver(function () {
            if (destroyed) return;
            stage.size({ width: host.clientWidth, height: host.clientHeight });
            drawGrid();
            updateEditorPositions();
            scheduleMinimap();
        });
        resizeObserver.observe(host);

        // ── Безопасный вызов .NET ──

        function safeInvoke(method, payload) {
            try {
                dotnetRef.invokeMethodAsync(method, payload).catch(function () { /* компонент мог освободиться */ });
            } catch (err) { /* ref освобождён */ }
        }

        // ── Старт ──

        (options.objects || []).forEach(function (dto) { upsert(dto); });
        restack();
        notifyEmpty();

        if (options.camera && typeof options.camera.scale === "number") setView(options.camera.x, options.camera.y, options.camera.scale);
        else fitToScreen();

        drawGrid();

        engines[canvasId] = {
            applyObjects: function (list) {
                (list || []).forEach(function (d) { upsert(d); });
                updateConnectionsFor((list || []).map(function (d) { return d.id; }));
                restack();
            },
            removeObjects: function (ids) { remove(ids || []); },
            resync: function (list, gridVisible, gridSize) {
                for (var key in objects) { objects[key].node.destroy(); delete objects[key]; }
                selection = [];
                transformer.nodes([]);
                transformer.hide();
                setBoard(gridVisible, gridSize);
                (list || []).forEach(function (d) { upsert(d); });
                restack();
                mainLayer.batchDraw();
                connLayer.batchDraw();
                drawRemoteSelection();
                scheduleMinimap();
                notifyEmpty();
            },
            applyPreview: applyPreview,
            showCursor: showCursor,
            hideCursor: hideCursor,
            setTool: setTool,
            setBoard: setBoard,
            setViewport: function (camera) { setView(camera.x, camera.y, camera.scale); },
            fitToScreen: fitToScreen,
            zoomIn: function () { zoomAt(stage.width() / 2, stage.height() / 2, 1.2); },
            zoomOut: function () { zoomAt(stage.width() / 2, stage.height() / 2, 1 / 1.2); },
            setMinimapVisible: setMinimapVisible,
            startConnect: function () { setTool("connect"); },
            editObject: function (id) { if (objects[id]) startEdit(id); },
            nextZ: function () { return maxZ() + 1; },
            setOwnActors: function (ids) {
                options.ownActorIds = (ids || []).map(String);
                refreshAllNodeStates();
            },
            duplicate: function (ids) {
                var target = ids && ids.length ? ids : selection.slice();
                clipboard = target.filter(function (id) { return objects[id]; }).map(function (id) { return serializeDto(objects[id].dto); });
                pasteClipboard();
            },
            selectAll: selectAll,
            deleteObjects: deleteObjects,
            setLocked: setLocked,
            setVisible: setVisible,
            setColor: setColor,
            bringToFront: bringToFront,
            sendToBack: sendToBack,
            copySelection: copySelection,
            pasteClipboard: pasteClipboard,
            undo: undo,
            redo: redo,
            exportPng: exportPng,
            exportJson: exportJson,
            addImage: function (dto) { upsert(dto); setSelection([dto.id]); },
            addToken: function (dto) { upsert(dto); setSelection([dto.id]); },
            updateTokenPortrait: function (actorId, url) {
                for (var key in objects) {
                    var d = objects[key].dto;
                    if (d.type === "token" && String(d.data.actorId) === String(actorId)) {
                        d._url = url;
                        if (objects[key].node._apply) objects[key].node._apply(d);
                    }
                }
                mainLayer.batchDraw();
            },
            getViewport: function () { return { x: view.x, y: view.y, scale: view.scale }; },
            getViewportCenter: function () {
                var p = screenToWorld(stage.width() / 2, stage.height() / 2);
                return { x: Math.round(p.x), y: Math.round(p.y) };
            },
            resetZoom: resetZoom,
            dispose: function () {
                destroyed = true;
                resizeObserver.disconnect();
                window.removeEventListener("keydown", onKeyDown);
                window.removeEventListener("keyup", onKeyUp);
                cursorOverlay.remove();
                hud.remove();
                minimapEl.remove();
                for (var id in editors) { editors[id].ta.remove(); delete editors[id]; }
                stage.destroy();
            }
        };

        return true;
    }

    // ── Публичный интерфейс JSInterop ──

    window.canvasInterop = {
        init: function (canvasId, dotnetRef, options) {
            return createEngine(canvasId, dotnetRef, options);
        },

        call: function (canvasId, method) {
            var engine = engines[canvasId];
            if (!engine) return null;
            var args = Array.prototype.slice.call(arguments, 2);
            var fn = engine[method];
            return fn ? fn.apply(engine, args) : null;
        },

        dispose: function (canvasId) {
            var engine = engines[canvasId];
            if (engine) {
                engine.dispose();
                delete engines[canvasId];
            }
        },

        // Скачивание файла без сервера: PNG-экспорт холста и JSON-бэкап (ТЗ п. 3.9).
        download: function (fileName, dataUrlOrText, isBase64) {
            var href = dataUrlOrText;
            if (!isBase64 && dataUrlOrText.indexOf("data:") !== 0) {
                dataUrlOrText = "data:application/json;charset=utf-8," + encodeURIComponent(dataUrlOrText);
                href = dataUrlOrText;
            }
            var a = document.createElement("a");
            a.href = href;
            a.download = fileName;
            document.body.appendChild(a);
            a.click();
            a.remove();
        },

        // Вставка изображения из файла в контейнер (после загрузки на сервер из .NET).
        dropHover: function (canvasId, on) {
            var host = document.getElementById(canvasId);
            if (host) host.classList.toggle("drop-hover", !!on);
        }
    };
})();
