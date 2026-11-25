const { createApp } = Vue;

createApp({
    data() {
        return {
            code: window.importCode,
            tab: 'bookmarks',
            page: 1,
            pageSize: 25,
            search: '',
            rows: [],
            totalCount: 0,
            totalPages: 0,
            loading: false,
            error: null,
            selected: null,
            editTitle: '',
            saving: false,
            message: null,
        };
    },
    computed: {
        isBookmarks() {
            return this.tab === 'bookmarks';
        },
    },
    async mounted() {
        await this.load();
    },
    methods: {
        async load() {
            this.loading = true;
            this.error = null;

            try {
                const url = `/gateway/imports/${encodeURIComponent(this.code)}/${this.tab}`
                    + `?page=${this.page}&pageSize=${this.pageSize}&search=${encodeURIComponent(this.search)}`;

                const data = await appApi.get(url);
                this.rows = data.items;
                this.totalCount = data.totalCount;
                this.totalPages = data.totalPages;
            } catch (error) {
                this.error = error.message;
            } finally {
                this.loading = false;
            }
        },
        switchTab(tab) {
            this.tab = tab;
            this.page = 1;
            this.search = '';
            this.selected = null;
            this.message = null;
            this.load();
        },
        searchNow() {
            this.page = 1;
            this.load();
        },
        async select(row) {
            this.message = null;
            this.error = null;

            try {
                const kind = this.isBookmarks ? 'bookmarks' : 'folders';
                this.selected = await appApi.get(`/gateway/${kind}/${row.id}`);
                this.editTitle = this.selected.title || '';
            } catch (error) {
                this.error = error.message;
            }
        },
        async save() {
            if (!this.selected) {
                return;
            }

            this.saving = true;
            this.error = null;
            this.message = null;

            try {
                const kind = this.isBookmarks ? 'bookmarks' : 'folders';
                await appApi.send(`/gateway/${kind}/${this.selected.id}`, 'PUT', { title: this.editTitle });

                this.selected.title = this.editTitle;
                const row = this.rows.find((item) => item.id === this.selected.id);
                if (row) {
                    row.title = this.editTitle;
                }

                this.message = 'Saved.';
            } catch (error) {
                this.error = error.message;
            } finally {
                this.saving = false;
            }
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
