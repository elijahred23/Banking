(() => {
    const form = document.getElementById('xml-form');
    const { TransferType: type, Rail: rail, ReceiverBankId: bank, ReceiverName: name,
        BeneficiaryAccountNumber: account, Scenario: scenario } = form.elements;
    const recipient = document.getElementById('recipient');
    const status = document.getElementById('xml-status');
    const output = document.querySelector('.wire-output');
    const code = output.querySelector('code');
    const checklist = document.getElementById('xml-missing');
    const copy = document.getElementById('copy-wire');
    const { swift, fedwire, institution } = form.dataset;
    let timer, request;

    function updateChoices() {
        const interbank = type.value === institution;
        document.getElementById('xml-title').textContent = interbank ? 'pacs.009.001.08' : 'pacs.008.001.08';
        document.getElementById('bank-tag').textContent = interbank ? 'Cdtr' : 'CdtrAgt';
        document.getElementById('master-source').hidden = !interbank;
        for (const section of form.querySelectorAll('[data-customer]')) {
            section.hidden = interbank;
            section.querySelectorAll('input,select').forEach(control => control.disabled = interbank);
        }
        for (const option of bank.options)
            option.disabled = interbank && option.dataset.rail === swift;
        if (bank.selectedOptions[0]?.disabled) {
            bank.value = name.value = account.value = recipient.value = '';
        }
        const international = bank.selectedOptions[0]?.dataset.rail === swift;
        for (const option of rail.options)
            option.disabled = interbank && option.value === swift;
        if (international) rail.value = swift;
        else if (interbank && rail.value === swift) rail.value = fedwire;
        for (const option of recipient.options)
            option.hidden = Boolean(bank.value && option.dataset.bank && option.dataset.bank !== bank.value);
    }

    function display(xml) {
        code.dataset.rawXml = xml;
        code.textContent = xml;
        window.bankingXmlViewer?.highlight(output);
    }

    async function preview(signal) {
        try {
            const data = new FormData(form);
            data.set('preview', 'true');
            const response = await fetch(form.action, { method: 'POST', body: data, signal,
                headers: { Accept: 'application/json' } });
            if (!response.headers.get('content-type')?.includes('application/json'))
                throw new Error('Preview unavailable. Check your session and try again.');
            const result = await response.json();
            if (signal.aborted) return;
            if (!response.ok) throw new Error(result.errors?.join(' ') || result.error);
            display(result.messages[0].xml);
            const malformed = scenario.value === 'MalformedIso';
            status.classList.toggle('problem', malformed);
            status.textContent = malformed ? 'This scenario deliberately truncates the XML.' : 'Preview ready. Check the parties and amount before submitting.';
            copy.disabled = false;
        } catch (error) {
            if (signal.aborted) return;
            status.classList.add('problem');
            status.textContent = error.message || 'Unable to generate XML.';
        }
    }

    function refresh() {
        clearTimeout(timer);
        request?.abort();
        updateChoices();
        copy.disabled = true;
        status.classList.remove('problem');
        const missing = Array.from(form.elements).filter(el => el.willValidate && !el.validity.valid);
        display('');
        checklist.replaceChildren();
        checklist.hidden = !missing.length;
        code.parentElement.hidden = Boolean(missing.length);
        if (missing.length) {
            status.textContent = 'Complete these fields to generate XML. Select a field to edit it.';
            for (const el of missing) {
                const button = document.createElement('button');
                button.type = 'button';
                const label = el.labels[0];
                button.append(label.querySelector('code').cloneNode(true), label.firstChild.textContent.trim());
                button.addEventListener('click', () => el.focus());
                checklist.append(button);
            }
            return;
        }
        status.textContent = 'Generating preview…';
        request = new AbortController();
        timer = setTimeout(() => preview(request.signal), 300);
    }

    const sampleStatus = document.getElementById('sample-status');
    const pick = options => options[Math.floor(Math.random() * options.length)];

    function fillRecipient(option) {
        recipient.selectedIndex = option.index;
        bank.value = option.dataset.bank;
        name.value = option.dataset.name;
        account.value = option.dataset.account;
    }

    function randomFill() {
        const interbank = type.value === institution;
        const banks = Array.from(bank.options).filter(option => option.value &&
            (rail.value === fedwire ? option.dataset.rail !== swift : option.dataset.rail === rail.value));
        const eligible = new Set(banks.map(option => option.value));
        const samples = Array.from(recipient.options).filter(option =>
            option.dataset.sample === 'yes' && eligible.has(option.dataset.bank));
        const sources = Array.from(form.elements.FromAccountId.options).filter(option => +option.dataset.cents > 0);

        if (!banks.length || (!interbank && (!samples.length || !sources.length))) {
            bank.value = recipient.value = name.value = account.value = '';
            sampleStatus.textContent = !interbank && !sources.length
                ? 'No open account has available funds.'
                : 'No lab example is available for this rail. Enter the destination manually or choose another rail.';
            refresh();
            return;
        }

        let limit = 1000;
        if (interbank) {
            bank.value = pick(banks).value;
        } else {
            const source = pick(sources);
            form.elements.FromAccountId.value = source.value;
            limit = Number(source.dataset.cents);
            fillRecipient(pick(samples));
        }
        const cents = 1 + Math.floor(Math.random() * limit);
        form.elements.Amount.value = (cents / 100).toFixed(2);
        form.elements.CustomerReference.value = 'PAY-' + crypto.randomUUID().replaceAll('-', '').slice(0, 16).toUpperCase();
        sampleStatus.textContent = 'Example filled. Review the details before submitting.';
        refresh();
    }

    document.getElementById('random-wire').addEventListener('click', randomFill);
    form.addEventListener('input', event => {
        sampleStatus.textContent = '';
        if (event.target === rail) {
            randomFill();
            return;
        }
        if (event.target === recipient && recipient.value) {
            fillRecipient(recipient.selectedOptions[0]);
        } else if (event.target === bank) {
            name.value = account.value = recipient.value = '';
        } else if (event.target === name || event.target === account) {
            recipient.value = '';
        }
        if ([bank, recipient].includes(event.target) && rail.value === swift &&
            bank.selectedOptions[0]?.dataset.rail !== swift) rail.value = fedwire;
        refresh();
    });
    copy.addEventListener('click', async () => {
        const xml = code.dataset.rawXml;
        try {
            await navigator.clipboard.writeText(xml);
            if (xml === code.dataset.rawXml) status.textContent = 'XML copied.';
        } catch {
            status.textContent = 'Select the XML and copy it manually.';
        }
    });
    refresh();
})();
