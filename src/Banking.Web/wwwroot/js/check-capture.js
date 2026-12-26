(() => {
    const button = document.getElementById('check-random');
    const status = document.getElementById('check-sample-status');
    const fields = button.form.elements;
    const submit = button.form.querySelector('.form-actions button');
    let generated = [];

    function sampleFiles(base64, name) {
        const bytes = Uint8Array.from(atob(base64), char => char.charCodeAt(0));
        const transfer = new DataTransfer();
        transfer.items.add(new File([bytes], name, { type: 'image/tiff' }));
        return transfer.files;
    }

    function clearOutdatedImages() {
        if (!generated.length) return;
        for (const [input, file] of generated) {
            if (input.files[0] === file) input.value = '';
        }
        generated = [];
        status.textContent = 'Check details changed. Choose matching TIFFs or use Random fill again.';
    }

    fields.Amount.addEventListener('input', clearOutdatedImages);
    fields.RawMicrLine.addEventListener('input', clearOutdatedImages);

    button.addEventListener('click', async () => {
        button.disabled = submit.disabled = true;
        status.textContent = 'Generating sample check…';
        try {
            const response = await fetch(button.dataset.url);
            if (response.status === 400) {
                status.textContent = await response.text();
                return;
            }
            if (!response.ok) throw new Error();
            const sample = await response.json();
            if (!Array.from(fields.DepositingAccountId.options).some(x => x.value === sample.depositingAccountId)) {
                status.textContent = 'The available accounts changed. Reload the page and try again.';
                return;
            }
            const front = sampleFiles(sample.front, `sample-check-${sample.number}-front.tiff`);
            const back = sampleFiles(sample.back, `sample-check-${sample.number}-back.tiff`);
            fields.DepositingAccountId.value = sample.depositingAccountId;
            fields.DepositorName.value = sample.depositorName;
            fields.Amount.value = sample.amount.toFixed(2);
            fields.RawMicrLine.value = sample.rawMicrLine;
            fields.FrontImage.files = front;
            fields.BackImage.files = back;
            generated = [fields.FrontImage, fields.BackImage].map(input => [input, input.files[0]]);
            status.textContent = 'Both sample images are attached. Review the check before capture.';
        } catch {
            status.textContent = 'Could not fill the sample. Try again or enter the check manually.';
        } finally {
            button.disabled = submit.disabled = false;
        }
    });
})();
