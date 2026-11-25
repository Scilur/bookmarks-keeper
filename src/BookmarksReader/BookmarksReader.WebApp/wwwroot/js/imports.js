const { createApp } = Vue;

createApp({
    data() {
        return {
            imports: [],
            loading: true,
            error: null,
            code: '',
            file: null,
            uploading: false,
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
        pickFile(event) {
            this.file = event.target.files[0] || null;
        },
        async upload() {
            if (!this.file || !this.code.trim()) {
                this.error = 'Choose a JSON file and enter a code.';
                return;
            }

            this.uploading = true;
            this.error = null;

            try {
                const form = new FormData();
                form.append('code', this.code.trim());
                form.append('file', this.file);

                await appApi.upload('/gateway/imports/upload', form);

                this.code = '';
                this.file = null;
                this.$refs.file.value = '';
                await this.load();
            } catch (error) {
                this.error = error.message;
            } finally {
                this.uploading = false;
            }
        },
        open(code) {
            window.location.href = `/Imports/Details/${encodeURIComponent(code)}`;
        },
        formatDate(value) {
            return value ? new Date(value).toLocaleString() : '—';
        },
    },
}).mount('#app');
