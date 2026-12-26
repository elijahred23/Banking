// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Database-backed form value pickers can fill one field or a correlated set of fields.
document.addEventListener("click", event => {
    const option = event.target.closest("[data-ach-values]");
    if (!option) return;

    const values = JSON.parse(option.dataset.achValues);
    Object.entries(values).forEach(([field, value]) => {
        const control = document.getElementById(field);
        if (!control) return;
        // A domestic beneficiary may support both rails. Keep an explicit Fedwire selection.
        const wire = option.closest("#wire-create-form");
        if (wire && values.ReceiverBankId && field === "Rail" &&
            control.value === wire.dataset.fedwire && value === wire.dataset.fednow) return;
        control.value = value;
        control.dispatchEvent(new Event("input", { bubbles: true }));
        control.dispatchEvent(new Event("change", { bubbles: true }));
    });

    const dropdown = option.closest(".dropdown")?.querySelector("[data-bs-toggle='dropdown']");
    if (dropdown && window.bootstrap) bootstrap.Dropdown.getOrCreateInstance(dropdown).hide();
});

(() => {
    const form = document.getElementById('shared-clock');
    if (!form) return;
    const advance = form.querySelector('[type=submit]');
    const result = document.getElementById('clock-result');
    const message = result.querySelector('span');
    let timeout;
    result.querySelector('button').addEventListener('click', () => {
        result.hidden = true;
        advance.focus();
    });

    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (advance.disabled) return;
        advance.disabled = true;
        clearTimeout(timeout);
        result.hidden = false;
        message.textContent = 'Advancing the shared clock for all banks…';
        try {
            const response = await fetch(form.action, {
                method: 'POST', body: new FormData(form), headers: { Accept: 'application/json' }
            });
            if (!response.ok || response.redirected) throw new Error();
            const { currentUtc } = await response.json();
            if (!currentUtc) throw new Error();
            document.getElementById('shared-time').textContent = currentUtc;
            message.textContent = 'All banks advanced to ' + currentUtc + '. Refresh to see updated processing results.';
            timeout = setTimeout(() => { result.hidden = true; }, 7000);
        } catch {
            message.textContent = 'Could not confirm the time change. Check the shared clock before trying again.';
        } finally {
            advance.disabled = false;
        }
    });
})();

// Keep a single copy of large ISO and NACHA payloads across all steps.
document.addEventListener("toggle", event => {
    const step = event.target;
    if (!step.matches(".journey-step") || !step.open) return;
    const journey = step.closest(".journey");
    const evidence = journey.querySelector(".journey-evidence");
    step.querySelector(".journey-slot").append(evidence);
}, true);
