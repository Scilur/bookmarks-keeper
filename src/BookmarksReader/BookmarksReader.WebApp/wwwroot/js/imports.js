const { createApp } = Vue;

createApp({
    data() {
        return {
            imports: [],
            loading: true,
            error: null,
            code: '',
            fileName: '',
            fileSize: null,
            fileLoading: false,
            uploadMessage: null,
            uploading: false,
            confirm: { visible: false, title: '', message: '', busy: false },
            pendingImport: null,
        };
    },
    async mounted() {
        await this.load();
    },
    methods: {
        async load() {
            this.loading = true;
            this.error = null;
            try {
                this.imports = await appApi.get('/gateway/imports');
            } catch (error) {
                this.error = error.message;
            } finally {
                this.loading = false;
            }
        },
        beginFilePick() {
            // Runs as soon as the user clicks the file control, before the OS dialog closes.
            this.error = null;
            this.uploadMessage = null;
            this.fileLoading = true;
        },
        cancelFilePick() {
            // Chrome fires "cancel" when the dialog is dismissed without choosing a file.
            this.fileLoading = false;
        },
        async pickFile(event) {
            const input = event.target;
            const selected = input.files && input.files[0] ? input.files[0] : null;
            const fullPath = input.value || '';
            const pathName = fullPath.split(/[\\/]/).pop() || '';
            const name = pathName || (selected ? selected.name : '');

            this.error = null;

            if (!name) {
                this.fileName = '';
                this.fileSize = null;
                this.fileLoading = false;
                return;
            }

            this.uploadMessage = null;
            this.fileName = name;
            this.fileSize = selected ? selected.size : null;
            this.fileLoading = true;

            try {
                await this.$nextTick();

                if (!this.code.trim()) {
                    this.code = (name.replace(/\.[^.]+$/, '') || name).trim();
                }
            } finally {
                this.fileLoading = false;
            }
        },
        async upload() {
            const input = this.$refs.file;
            const file = input && input.files ? input.files[0] : null;

            if (!file || !this.code.trim()) {
                this.error = 'Choose a JSON file and enter a code.';
                return;
            }

            this.uploading = true;
            this.error = null;

            try {
                const form = new FormData();
                form.append('code', this.code.trim());
                form.append('file', file);

                const requestedCode = this.code.trim();
                const result = await appApi.upload('/gateway/imports/upload', form);

                this.uploadMessage = result && result.code && result.code !== requestedCode
                    ? `Import saved as "${result.code}" because "${requestedCode}" is already in use.`
                    : `Import saved as "${result && result.code ? result.code : requestedCode}".`;

                this.code = '';
                this.fileName = '';
                this.fileSize = null;
                input.value = '';
                await this.load();
            } catch (error) {
                this.error = error.message;
            } finally {
                this.uploading = false;
            }
        },
        formatSize(bytes) {
            if (typeof bytes !== 'number') {
                return '';
            }

            return bytes >= 1048576
                ? `${(bytes / 1048576).toFixed(1)} MB`
                : `${Math.max(1, Math.round(bytes / 1024))} KB`;
        },
        open(code) {
            window.location.href = `/Imports/Details/${encodeURIComponent(code)}`;
        },
        askDelete(item) {
            this.pendingImport = item;
            this.confirm.title = 'Delete import';
            this.confirm.message = `Delete import "${item.code}" with all its folders, bookmarks and descriptions? This cannot be undone.`;
            this.confirm.busy = false;
            this.confirm.visible = true;
        },
        cancelConfirm() {
            if (this.confirm.busy) {
                return;
            }

            this.confirm.visible = false;
            this.pendingImport = null;
        },
        async runConfirm() {
            if (!this.pendingImport || this.confirm.busy) {
                return;
            }

            this.confirm.busy = true;
            this.error = null;

            try {
                await appApi.request(`/gateway/imports/${encodeURIComponent(this.pendingImport.code)}`, { method: 'DELETE' });
                this.confirm.visible = false;
                this.pendingImport = null;
                await this.load();
            } catch (error) {
                this.error = error.message;
            } finally {
                this.confirm.busy = false;
            }
        },
        formatDate(value) {
            return value ? new Date(value).toLocaleString() : '—';
        },
    },
}).mount('#app');
