// ─────────────────────────────────────────────────────────────────────────────
// Ассистент Хранителя — клиентские JS-вспомогательные функции (Фаза 0).
//
// Файл — точка входа для JSInterop. Здесь же в Фазе 3 подключается динамическая
// загрузка модуля холста (Konva.js): отрисовка 500+ объектов идёт на одном
// <canvas>, Blazor передаёт только координаты и метаданные (решение №2 из
// Architecture Review). Никаких внешних CDN: всё локально, офлайн-режим.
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
    }
};
