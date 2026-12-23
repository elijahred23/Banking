(() => {
    const form = document.getElementById('ach-create');
    const button = document.getElementById('ach-random');
    const status = document.getElementById('ach-sample-status');
    const submit = form.querySelector('[type=submit]');
    const purpose = form.elements.Purpose;
    let pending;

    function cancel() {
        pending?.abort();
        pending = null;
        button.disabled = submit.disabled = false;
        status.textContent = '';
    }

    async function fill() {
        cancel();
        const request = pending = new AbortController();
        button.disabled = submit.disabled = true;
        status.classList.remove('text-danger');
        status.textContent = 'Finding a matching ACH example…';
        const data = new FormData();
        data.set('purpose', purpose.value);
        data.set('__RequestVerificationToken', form.elements.__RequestVerificationToken.value);
        try {
            const response = await fetch(button.dataset.url, { method: 'POST', body: data, signal: request.signal });
            if (response.status === 400 && response.headers.get('content-type')?.includes('text/plain'))
                throw new Error(await response.text());
            if (!response.ok || !response.headers.get('content-type')?.includes('application/json'))
                throw new Error('Unable to load an example. Check your session and try again.');
            const sample = await response.json();
            if (request.signal.aborted) return;
            for (const [key, value] of Object.entries(sample)) {
                const field = form.elements[key[0].toUpperCase() + key.slice(1)];
                field.value = value;
            }
            window.jQuery?.(form).data('validator')?.resetForm();
            status.textContent = '$' + sample.amount + ' · ' + sample.receiverName + ' · Review before queueing.';
        } catch (error) {
            if (request.signal.aborted) return;
            status.classList.add('text-danger');
            status.textContent = error.message;
        } finally {
            if (pending === request) {
                pending = null;
                button.disabled = submit.disabled = false;
            }
        }
    }

    form.addEventListener('input', cancel);
    purpose.addEventListener('change', event => {
        // The existing Show values picker sets a complete profile itself.
        if (event.isTrusted) fill();
    });
    button.addEventListener('click', fill);
})();
