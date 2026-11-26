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
            confirm: { visible: false, title: '', message: '', busy: false },
            pendingDelete: null,
        };
    },
    computed: {
        isBookmarks() {
            return this.tab === 'bookmarks';
        },
        isFolders() {
            return this.tab === 'folders';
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
                const params = new URLSearchParams({
                    page: this.page,
                    pageSize: this.pageSize,
                    search: this.search,
                });

                const url = `/gateway/imports/${encodeURIComponent(this.code)}/${this.tab}?${params.toString()}`;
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
                this.selected = await appApi.get(`/gateway/${this.tab}/${row.id}`);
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
                await appApi.send(`/gateway/${this.tab}/${this.selected.id}`, 'PUT', { title: this.editTitle });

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
        askDeleteSelected() {
            if (!this.selected) {
                return;
            }

            const isBookmark = this.isBookmarks;
            const label = this.selected.title || this.selected.url || `#${this.selected.id}`;

            this.pendingDelete = { kind: this.tab, id: this.selected.id };
            this.confirm.title = isBookmark ? 'Delete bookmark' : 'Delete folder';
            this.confirm.message = isBookmark
                ? `Delete bookmark "${label}"? Its description will be removed if no other bookmark references it.`
                : `Delete folder "${label}" with all nested folders and bookmarks? Their descriptions will be removed if nobody else references them.`;
            this.confirm.busy = false;
            this.confirm.visible = true;
        },
        askDeleteImport() {
            this.pendingDelete = { kind: 'imports', code: this.code };
            this.confirm.title = 'Delete import';
            this.confirm.message = `Delete import "${this.code}" with all its folders, bookmarks and descriptions? This cannot be undone.`;
            this.confirm.busy = false;
            this.confirm.visible = true;
        },
        cancelConfirm() {
            if (this.confirm.busy) {
                return;
            }

            this.confirm.visible = false;
            this.pendingDelete = null;
        },
        async runConfirm() {
            if (!this.pendingDelete || this.confirm.busy) {
                return;
            }

            this.confirm.busy = true;
            this.error = null;

            try {
                if (this.pendingDelete.kind === 'imports') {
                    await appApi.request(`/gateway/imports/${encodeURIComponent(this.pendingDelete.code)}`, { method: 'DELETE' });
                    window.location.href = '/Imports';
                    return;
                }

                await appApi.request(`/gateway/${this.pendingDelete.kind}/${this.pendingDelete.id}`, { method: 'DELETE' });

                this.confirm.visible = false;
                this.pendingDelete = null;
                this.selected = null;

                if (this.rows.length === 1 && this.page > 1) {
                    this.page--;
                }

                await this.load();
            } catch (error) {
                this.error = error.message;
            } finally {
                this.confirm.busy = false;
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
        pretty(value) {
            if (!value) {
                return '';
            }

            try {
                return JSON.stringify(JSON.parse(value), null, 2);
            } catch (error) {
                return value;
            }
        },
    },
}).mount('#app');
