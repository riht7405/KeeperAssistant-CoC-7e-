// ─────────────────────────────────────────────────────────────────────────────
// Ассистент Хранителя — клиентские JS-вспомогательные функции.
//
// Фаза 0: антифоргери-cookie, буфер обмена.
// Фаза 1: хранилище раскладки рабочего пространства (localStorage) и механика
// плавающих окон: перетаскивание и изменение размера прямо в JS (без ре-рендеров
// Blazor на каждый кадр мыши — геометрия уходит в .NET только по завершении).
// Фаза 3: здесь же подключается динамическая загрузка модуля холста (Konva.js):
// отрисовка 500+ объектов на одном <canvas>, Blazor передаёт только координаты и
// метаданные (решение №2 из Architecture Review). Никаких внешних CDN: всё локально.
// ─────────────────────────────────────────────────────────────────────────────

window.appInterop = {
    // Читаемая антифоргери-cookie для fetch-запросов из WASM (заголовок X-XSRF-TOKEN).
    getXsrfToken: function () {
        var match = document.cookie.match(/(?:^|;\s*)XSRF-TOKEN=([^;]*)/);
        return match ? decodeURIComponent(match[1]) : "";
    },

    // Копирование ссылки-приглашения в буфер обмена.
    copyToClipboard: function (text) {
        if (navigator.clipboard && window.isSecureContext !== false) {
            return navigator.clipboard.writeText(text);
        }
        var input = document.createElement("textarea");
        input.value = text;
        document.body.appendChild(input);
        input.select();
        try { document.execCommand("copy"); } catch (e) { /* noop */ }
        document.body.removeChild(input);
        return Promise.resolve();
    },

    // Показать элемент (например, блок приглашений по кнопке «Пригласить» в шапке):
    // плавная прокрутка + короткая подсветка рамки.
    scrollIntoView: function (elementId) {
        var el = document.getElementById(elementId);
        if (!el) return;
        el.scrollIntoView({ behavior: "smooth", block: "nearest" });
        el.classList.remove("flash");
        void el.offsetWidth; // перезапуск CSS-анимации
        el.classList.add("flash");
        setTimeout(function () { el.classList.remove("flash"); }, 1600);
    },

    // Скрытые InputFile холста (изображение — 0, JSON-импорт — последний).
    // Открываем системный диалог выбора файла.
    clickFileInput: function (index) {
        var inputs = document.querySelectorAll(".canvas-surface input[type=file]");
        var el = inputs[index >= 0 && index < inputs.length ? index : 0];
        if (el) el.click();
    }
};

// ── Хранилище раскладки рабочего пространства (перезаходы без потери окон) ──
window.kaStorage = {
    get: function (key) {
        try { return window.localStorage.getItem(key); } catch (e) { return null; }
    },
    set: function (key, value) {
        try { window.localStorage.setItem(key, value); } catch (e) { /* noop */ }
    }
};

// ── Плавающие окна: перетаскивание за шапку и изменение размера за правый нижний угол ──
window.floatingWin = (function () {
    var active = {}; // elementId -> { dispose }

    function startDrag(e, el, handle, dotnetRef, mode) {
        if (e.button !== 0) return;
        e.preventDefault();

        var rect = el.getBoundingClientRect();
        var startX = e.clientX, startY = e.clientY;
        var origin = { x: rect.left, y: rect.top, w: rect.width, h: rect.height };
        var viewport = {
            w: window.innerWidth,
            h: window.innerHeight,
            minW: 320, minH: 120
        };

        function onMove(ev) {
            var dx = ev.clientX - startX;
            var dy = ev.clientY - startY;
            if (mode === "move") {
                var x = Math.max(0, Math.min(origin.x + dx, viewport.w - 120));
                var y = Math.max(0, Math.min(origin.y + dy, viewport.h - 48));
                el.style.left = x + "px";
                el.style.top = y + "px";
            } else {
                var w = Math.max(viewport.minW, origin.w + dx);
                var h = Math.max(viewport.minH, origin.h + dy);
                el.style.width = w + "px";
                el.style.height = h + "px";
            }
        }

        function finish() {
            window.removeEventListener("pointermove", onMove);
            window.removeEventListener("pointerup", finish);
            // offsetLeft/Top — позиция относительно offsetParent (рабочей области),
            // именно она хранится в раскладке и переживает перезаход.
            var payload = mode === "move"
                ? { x: el.offsetLeft, y: el.offsetTop }
                : { w: el.offsetWidth, h: el.offsetHeight };
            dotnetRef.invokeMethodAsync("OnWindowGesture", mode, payload.x || 0, payload.y || 0, payload.w || 0, payload.h || 0)
                .catch(function () { /* окно могло закрыться */ });
        }

        window.addEventListener("pointermove", onMove);
        window.addEventListener("pointerup", finish);
    }

    return {
        // Подключает поведение к корню окна; вызывается из OnAfterRenderAsync компонента.
        init: function (elementId, dotnetRef) {
            var el = document.getElementById(elementId);
            if (!el || active[elementId]) return;

            var header = el.querySelector(".fwin-header");
            var grip = el.querySelector(".fwin-resize");

            function headerDown(e) { startDrag(e, el, header, dotnetRef, "move"); }
            function gripDown(e) { startDrag(e, el, grip, dotnetRef, "resize"); }

            if (header) header.addEventListener("pointerdown", headerDown);
            if (grip) grip.addEventListener("pointerdown", gripDown);

            active[elementId] = {
                dispose: function () {
                    if (header) header.removeEventListener("pointerdown", headerDown);
                    if (grip) grip.removeEventListener("pointerdown", gripDown);
                    delete active[elementId];
                }
            };
        },

        dispose: function (elementId) {
            var entry = active[elementId];
            if (entry) entry.dispose();
        }
    };
})();
