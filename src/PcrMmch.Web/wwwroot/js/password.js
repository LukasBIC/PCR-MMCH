// Ukazatel splnění pravidel hesla (ZoKB) – jen pomůcka, rozhoduje kontrola na serveru.
(function () {
    const form = document.getElementById('zmena-hesla');
    if (!form) return;
    const pwd = form.querySelector('input[name="Input.NewPassword"]');
    const confirm = form.querySelector('input[name="Input.ConfirmPassword"]');
    const forbidden = (pwd.dataset.forbidden || '').split(' ').filter(Boolean);
    const fold = s => s.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
    const item = r => form.querySelector('[data-rule="' + r + '"]');
    const groupsInfo = form.querySelector('[data-groups]');

    function set(rule, ok, empty) {
        const li = item(rule);
        li.classList.toggle('ok', !empty && ok);
        li.classList.toggle('fail', !empty && !ok);
    }

    function update() {
        const p = pwd.value;
        const empty = p.length === 0;
        let lower = false, upper = false, digit = false, special = false;
        for (const ch of p) {
            if (/\p{Ll}/u.test(ch)) lower = true;
            else if (/\p{Lu}/u.test(ch)) upper = true;
            else if (/\p{Nd}/u.test(ch)) digit = true;
            else special = true;
        }
        const groups = [lower, upper, digit, special].filter(Boolean).length;
        set('length', p.length >= 12, empty);
        set('groups', groups >= 3, empty);
        groupsInfo.textContent = empty ? '' : ' (splněno ' + groups + ' ze 4)';
        const f = fold(p);
        set('name', !forbidden.some(part => f.includes(part)), empty);
        set('match', confirm.value.length > 0 && confirm.value === p, confirm.value.length === 0);
    }

    pwd.addEventListener('input', update);
    confirm.addEventListener('input', update);
    update();
})();
