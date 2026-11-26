const { createApp } = Vue;

createApp({
    data() {
        return {
            imports: [],
            selectedCode: 'ALL',
            stats: null,
            title: '',
            loading: false,
            error: null,
        };
    },
    async mounted() {
        await this.loadImports();
        await this.load();
    },
    methods: {
        async loadImports() {
            try {
                this.imports = await appApi.get('/gateway/imports');
            } catch (error) {
                this.error = error.message;
            }
        },
        async load() {
            this.loading = true;
            this.error = null;

            try {
                const code = this.selectedCode || 'ALL';
                const data = await appApi.get(`/gateway/statistics?code=${encodeURIComponent(code)}`);

                // All imports: the response is the counters; one import: document + counters.
                this.stats = data && data.statistics ? data.statistics : data;
                this.title = data && data.document
                    ? `Import: ${data.document.code} (#${data.document.id})`
                    : 'Import: ALL (all imports)';
            } catch (error) {
                this.stats = null;
                this.title = '';
                this.error = error.message;
            } finally {
                this.loading = false;
            }
        },
        percentOfLinks(value) {
            if (!this.stats || !this.stats.links) {
                return value > 0 ? '100%' : '0%';
            }

            return `${Math.min(100, (value * 100) / this.stats.links)}%`;
        },
        percent(value) {
            if (!this.stats || !this.stats.links) {
                return '0.0%';
            }

            return `${((value * 100) / this.stats.links).toFixed(1)}%`;
        },
        formatUtc(value) {
            if (!value) {
                return '—';
            }

            // Same presentation as the -stat command: UTC without milliseconds.
            return `${new Date(value).toISOString().slice(0, 19).replace('T', ' ')} UTC`;
        },
    },
}).mount('#app');
