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
            conflict: { visible: false, code: '', newCode: '', file: null, requestedCode: '', busy: false },
            metadataScope: 'ALL',
            metadataFiles: {
                descriptions: { file: null, name: '' },
                transcripts: { file: null, name: '' },
            },
            importingPart: null,
            exportingPart: null,
            metadataMessage: null,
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
        selectedFile() {
            const input = this.$refs.file;
            return input && input.files ? input.files[0] : null;
        },
        async upload() {
            const file = this.selectedFile();

            if (!file || !this.code.trim()) {
                this.error = 'Choose a JSON file and enter a code.';
                return;
            }

            await this.sendUpload(file, this.code.trim(), {});
        },
        async sendUpload(file, code, options) {
            this.uploading = true;
            this.error = null;

            try {
                const form = new FormData();
                form.append('file', file);
                form.append('code', code || '');

                if (options.overwrite) {
                    form.append('overwrite', 'true');
                }

                if (options.overrideCode) {
                    form.append('overrideCode', 'true');
                }

                const result = await appApi.upload('/gateway/imports/upload', form);
                const savedAs = result && result.code ? result.code : code;
                const descriptions = result && result.descriptions ? result.descriptions : 0;

                this.uploadMessage = savedAs !== code
                    ? `Import saved as "${savedAs}" because "${code}" is already in use.`
                    : `Import saved as "${savedAs}"${descriptions > 0 ? ` with ${descriptions} descriptions` : ''}.`;

                this.closeConflict();
                this.resetPicker();
                await this.load();
                return true;
            } catch (error) {
                if (error.status === 409 && error.body && error.body.codeExists) {
                    this.conflict = {
                        visible: true,
                        code: error.body.codeExists,
                        newCode: error.body.suggestedCode || error.body.codeExists,
                        file,
                        requestedCode: code,
                        busy: false,
                    };
                    return false;
                }

                this.error = error.message;
                return false;
            } finally {
                this.uploading = false;
            }
        },
        async importWithNewCode() {
            const newCode = this.conflict.newCode.trim();

            if (!this.conflict.file || !newCode) {
                return;
            }

            this.conflict.busy = true;

            try {
                await this.sendUpload(this.conflict.file, newCode, { overrideCode: true });
            } finally {
                if (this.conflict.visible) {
                    this.conflict.busy = false;
                }
            }
        },
        async replaceExisting() {
            if (!this.conflict.file) {
                return;
            }

            this.conflict.busy = true;

            try {
                await this.sendUpload(this.conflict.file, this.conflict.code, { overwrite: true });
            } finally {
                if (this.conflict.visible) {
                    this.conflict.busy = false;
                }
            }
        },
        cancelConflict() {
            if (this.conflict.busy) {
                return;
            }

            this.conflict.visible = false;
            this.conflict.file = null;
        },
        closeConflict() {
            this.conflict.visible = false;
            this.conflict.file = null;
            this.conflict.busy = false;
        },
        resetPicker() {
            this.code = '';
            this.fileName = '';
            this.fileSize = null;

            const input = this.$refs.file;
            if (input) {
                input.value = '';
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
        exportUrl(code) {
            return `/gateway/imports/${encodeURIComponent(code)}/export`;
        },
        exportMetadata(part) {
            const scope = this.metadataScope || 'ALL';
            this.exportingPart = part;

            // The response is an attachment, so the page stays where it is.
            window.location.assign(`/gateway/metadata/${part}/export?code=${encodeURIComponent(scope)}`);
            setTimeout(() => { this.exportingPart = null; }, 1500);
        },
        pickMetadataFile(event, part) {
            const input = event.target;
            const file = input.files && input.files[0] ? input.files[0] : null;
            const entry = this.metadataFiles[part];

            entry.file = file;
            entry.name = file ? `${file.name} · ${this.formatSize(file.size)}` : '';
            this.metadataMessage = null;
        },
        async importMetadata(part) {
            const entry = this.metadataFiles[part];

            if (!entry.file) {
                this.error = `Choose a ${part} JSON file.`;
                return;
            }

            this.importingPart = part;
            this.error = null;
            this.metadataMessage = null;

            try {
                const form = new FormData();
                form.append('file', entry.file);

                const result = await appApi.upload(`/gateway/metadata/${part}/import`, form);
                this.metadataMessage = this.describeMetadataImport(part, result);
                this.resetMetadataPicker(part);
                await this.load();
            } catch (error) {
                this.error = error.message;
            } finally {
                this.importingPart = null;
            }
        },
        describeMetadataImport(part, result) {
            const counts = (result && result[part]) || { inserted: 0, updated: 0, skipped: 0 };
            const label = part === 'descriptions' ? 'Descriptions' : 'Transcripts';

            return `${label}: ${counts.inserted} added, ${counts.updated} replaced, ${counts.skipped} kept.`;
        },
        resetMetadataPicker(part) {
            const entry = this.metadataFiles[part];

            entry.file = null;
            entry.name = '';

            const input = part === 'descriptions' ? this.$refs.descriptionFileInput : this.$refs.transcriptFileInput;
            if (input) {
                input.value = '';
            }
        },        open(code) {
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
