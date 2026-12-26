// В таблице комплектования Enter подтверждает ввод в многострочном поле.
// Shift+Enter сохраняет стандартное поведение textarea и вставляет новую строку.
document.addEventListener("keydown", event => {
    const target = event.target;
    if (!(target instanceof HTMLTextAreaElement) || !target.classList.contains("composition-text-cell")) return;
    if (event.key !== "Enter" || event.shiftKey || event.isComposing) return;

    event.preventDefault();
    target.blur(); // вызывает onchange Blazor и сохраняет введённое значение
}, true);
