// Money fields fill cents-first, like a bank app: digits shift in from the right ("1" → 0,01, "1250" → 12,50),
// so the keypad only needs digits. Pasted text ("R$ 1.234,56", "1234.5") is read as an amount.
// Markup: <input type="text" inputmode="numeric" data-money="FieldName">. The visible field carries no name;
// data-money names the form field that receives the invariant value ("1234.56") the server binds.
// An empty data-money formats only, for fields the page script reads itself.
window.householdApp ??= {};

if (!window.householdApp.money) {
    const maxDigits = 13;

    function separators() {
        const meta = document.querySelector('meta[name="money-format"]');
        return { decimal: meta?.dataset.decimal ?? '.', group: meta?.dataset.group ?? ',' };
    }

    // Formatted amounts always end in two decimals, so the digits alone are the cents.
    function toCents(text) {
        const digits = String(text ?? '').replace(/\D/g, '').replace(/^0+/, '').slice(0, maxDigits);
        return digits ? parseInt(digits, 10) : 0;
    }

    function format(cents) {
        const { decimal, group } = separators();
        const abs = Math.abs(cents);
        const whole = Math.floor(abs / 100).toString().replace(/\B(?=(\d{3})+(?!\d))/g, group);
        return (cents < 0 ? '-' : '') + whole + decimal + String(abs % 100).padStart(2, '0');
    }

    // A separator followed by one or two trailing digits marks the decimals; any other separator groups thousands.
    function parsePasted(text) {
        const cleaned = String(text ?? '').replace(/[^\d.,]/g, '');
        const decimals = cleaned.match(/^(.*)[.,](\d{1,2})$/);
        if (decimals) {
            const whole = decimals[1].replace(/\D/g, '') || '0';
            return toCents(whole + decimals[2].padEnd(2, '0'));
        }
        const digits = cleaned.replace(/\D/g, '');
        return digits ? toCents(digits + '00') : null;
    }

    function apply(input, cents) {
        input.value = cents ? format(cents) : '';
        const name = input.dataset.money;
        const target = name && input.form?.elements.namedItem(name);
        if (target) target.value = cents ? (cents / 100).toFixed(2) : '';
        if (document.activeElement === input) {
            const end = input.value.length;
            input.setSelectionRange(end, end);
        }
    }

    // Capture phase: the field is reformatted before the page's own input listeners read it.
    document.addEventListener('input', (e) => {
        const input = e.target;
        if (!(input instanceof HTMLInputElement) || !input.matches('[data-money]') || input.readOnly) return;
        apply(input, toCents(input.value));
    }, true);

    document.addEventListener('paste', (e) => {
        const input = e.target;
        if (!(input instanceof HTMLInputElement) || !input.matches('[data-money]') || input.readOnly) return;
        const cents = parsePasted(e.clipboardData?.getData('text'));
        e.preventDefault();
        if (cents === null) return;
        apply(input, cents);
        input.dispatchEvent(new Event('input', { bubbles: true }));
    }, true);

    window.householdApp.money = { toCents, format, parsePasted };
}
