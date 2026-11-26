const { createApp } = Vue;

createApp({
    data() {
        const context = window.folderContext || {};

        return {
            code: context.code,
            folderId: context.folderId,
            path: context.path || '',
            folderTitle: '',
            page: 1,
            pageSize: 25,
            search: '',
            rows: [],
            totalCount: 0,
            totalPages: 0,
            loading: false,
            error: null,
        };
    },
    computed: {
        backUrl() {
            const base = `/Imports/Details/${encodeURIComponent(this.code)}?tab=folders`;
            return this.path ? `${base}&expand=${this.path}` : base;
        },
    },
    async mounted() {
        await this.loadFolder();
        await this.load();
    },
    methods: {
        async loadFolder() {
            try {
                const folder = await appApi.get(`/gateway/folders/${this.folderId}`);
                this.folderTitle = folder.title || `#${this.folderId}`;
            } catch (error) {
                this.error = error.message;
            }
        },
        async load() {
            this.loading = true;
            this.error = null;

            try {
                const params = new URLSearchParams({
                    folderId: this.folderId,
                    page: this.page,
                    pageSize: this.pageSize,
                    search: this.search,
                });

                const data = await appApi.get(
                    `/gateway/imports/${encodeURIComponent(this.code)}/bookmarks?${params.toString()}`);

                this.rows = data.items;
                this.totalCount = data.totalCount;
                this.totalPages = data.totalPages;
            } catch (error) {
                this.error = error.message;
            } finally {
                this.loading = false;
            }
        },
        searchNow() {
            this.page = 1;
            this.load();
        },
        async go(page) {
            if (page < 1 || page > this.totalPages || page === this.page) {
                return;
            }

            this.page = page;
            await this.load();
        },
        descriptionClass(row) {
            if (!row || !row.descriptionStatus) {
                return 'bg-secondary';
            }

            if (row.descriptionStatus !== 'Processed') {
                return 'bg-warning text-dark';
            }

            return row.descriptionIsSuccess === true ? 'bg-success' : 'bg-danger';
        },
    },
}).mount('#app');
