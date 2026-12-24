(function () {
    const tokenInput = document.querySelector('input[name="__RequestVerificationToken"]');
    const token = tokenInput ? tokenInput.value : '';

    async function request(url, options) {
        const settings = Object.assign({}, options || {});
        settings.headers = Object.assign({ RequestVerificationToken: token }, settings.headers || {});

        const response = await fetch(url, settings);
        const text = await response.text();

        let body = null;
        try {
            body = text ? JSON.parse(text) : null;
        } catch (error) {
            body = text;
        }

        if (!response.ok) {
            const error = new Error(body && body.error ? body.error : `Request failed with ${response.status}.`);
            error.status = response.status;
            error.body = body;
            throw error;
        }

        return body;
    }

    window.appApi = {
        request,
        get(url) {
            return request(url);
        },
        send(url, method, payload) {
            return request(url, {
                method,
                headers: { 'Content-Type': 'application/json' },
                body: payload === undefined ? undefined : JSON.stringify(payload),
            });
        },
        upload(url, formData) {
            return request(url, { method: 'POST', body: formData });
        },
    };
})();
