const { createApp } = Vue;

const SPLIT_STORAGE_KEY = 'details.splitPercent';
const SPLIT_DEFAULT = 58;

function readSplitPercent() {
    try {
        const stored = Number(localStorage.getItem(SPLIT_STORAGE_KEY));
        return Number.isFinite(stored) && stored >= 34 && stored <= 80 ? stored : SPLIT_DEFAULT;
    } catch (error) {
        return SPLIT_DEFAULT;
    }
}

function saveSplitPercent(value) {
    try {
        localStorage.setItem(SPLIT_STORAGE_KEY, String(Math.round(value * 10) / 10));
    } catch (error) {
        // Private mode or a disabled storage: the width simply is not remembered.
    }
}

createApp({
    mixins: [window.linkViewerMixin],
    data() {
        const params = new URLSearchParams(window.location.search);

        return {
            code: window.importCode,
            tab: params.get('tab') === 'folders' ? 'folders' : 'bookmarks',
            expandPath: params.get('expand'),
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
            folderRows: [],
            folderLoading: false,
            folderLoaded: false,
            splitPercent: readSplitPercent(),
            resizing: false,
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
        if (this.isFolders) {
            await this.loadFolders();

            if (this.expandPath) {
                await this.expandTo(this.expandPath.split(',').map(Number).filter((id) => id > 0));
            }

            return;
        }

        await this.load();
    },
    beforeUnmount() {
        this.stopResize();
    },
    methods: {
        startResize(event) {
            event.preventDefault();
            this.resizing = true;
            window.addEventListener('mousemove', this.onResizeMove);
            window.addEventListener('mouseup', this.stopResize);
            document.body.classList.add('resizing-split');
        },
        onResizeMove(event) {
            const container = this.$refs.split;

            if (!this.resizing || !container) {
                return;
            }

            const rect = container.getBoundingClientRect();
            if (rect.width <= 0) {
                return;
            }

            const percent = ((event.clientX - rect.left) / rect.width) * 100;
            this.splitPercent = Math.min(80, Math.max(34, percent));
        },
        stopResize() {
            if (!this.resizing) {
                return;
            }

            this.resizing = false;
            window.removeEventListener('mousemove', this.onResizeMove);
            window.removeEventListener('mouseup', this.stopResize);
            document.body.classList.remove('resizing-split');
            saveSplitPercent(this.splitPercent);
        },
        resetSplit() {
            this.splitPercent = SPLIT_DEFAULT;
            saveSplitPercent(this.splitPercent);
        },
        nudgeSplit(delta) {
            this.splitPercent = Math.min(80, Math.max(34, this.splitPercent + delta));
            saveSplitPercent(this.splitPercent);
        },
        async load() {
            this.loading = true;
            this.error = null;

            try {
                const params = new URLSearchParams({
                    page: this.page,
                    pageSize: this.pageSize,
                    search: this.search,
                });

                const url = `/gateway/imports/${encodeURIComponent(this.code)}/bookmarks?${params.toString()}`;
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
            this.selected = null;
            this.message = null;

            window.history.replaceState(null, '', `?tab=${tab}`);

            if (tab === 'folders' && !this.folderLoaded) {
                this.loadFolders();
                return;
            }

            if (tab === 'bookmarks' && this.rows.length === 0) {
                this.load();
            }
        },
        searchNow() {
            this.page = 1;
            this.load();
        },
        async select(row) {
            this.message = null;
            this.error = null;

            try {
                this.selected = await appApi.get(`/gateway/bookmarks/${row.id}`);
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
                await appApi.send(`/gateway/bookmarks/${this.selected.id}`, 'PUT', { title: this.editTitle });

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
        async loadFolders() {
            this.folderLoading = true;
            this.error = null;

            try {
                const items = await appApi.get(`/gateway/imports/${encodeURIComponent(this.code)}/folders/children`);
                this.folderRows = items.map((item) => this.toTreeRow(item, 0));
                this.folderLoaded = true;
            } catch (error) {
                this.error = error.message;
            } finally {
                this.folderLoading = false;
            }
        },
        toTreeRow(item, level) {
            return {
                id: item.id,
                title: item.title,
                parentId: item.parentId,
                depth: item.depth,
                folderCount: item.folderCount,
                bookmarkCount: item.bookmarkCount,
                level,
                expanded: false,
                loaded: false,
                loading: false,
            };
        },
        async toggleFolder(row) {
            if (!row || row.folderCount === 0) {
                return;
            }

            if (row.expanded) {
                this.collapseFolder(row);
                return;
            }

            await this.loadChildren(row);
        },
        async loadChildren(row) {
            row.loading = true;
            this.error = null;

            try {
                const items = await appApi.get(
                    `/gateway/imports/${encodeURIComponent(this.code)}/folders/children?parentId=${row.id}`);
                const index = this.folderRows.findIndex((item) => item.id === row.id);

                if (index < 0) {
                    return;
                }

                const children = items.map((item) => this.toTreeRow(item, row.level + 1));
                this.folderRows.splice(index + 1, this.descendantCount(row), ...children);
                row.expanded = true;
                row.loaded = true;
            } catch (error) {
                this.error = error.message;
            } finally {
                row.loading = false;
            }
        },
        collapseFolder(row) {
            const index = this.folderRows.findIndex((item) => item.id === row.id);

            if (index < 0) {
                return;
            }

            this.folderRows.splice(index + 1, this.descendantCount(row));
            row.expanded = false;
            row.loaded = false;
        },
        descendantCount(row) {
            const index = this.folderRows.findIndex((item) => item.id === row.id);

            if (index < 0) {
                return 0;
            }

            let count = 0;

            for (let i = index + 1; i < this.folderRows.length && this.folderRows[i].level > row.level; i++) {
                count++;
            }

            return count;
        },
        async expandTo(ids) {
            for (const id of ids) {
                const row = this.folderRows.find((item) => item.id === id);

                if (!row || row.folderCount === 0) {
                    return;
                }

                await this.loadChildren(row);
            }
        },
        async reloadFolders() {
            const expanded = this.folderRows.filter((row) => row.expanded).map((row) => row.id);
            await this.loadFolders();

            for (const id of expanded) {
                const row = this.folderRows.find((item) => item.id === id);

                if (row) {
                    await this.loadChildren(row);
                }
            }
        },
        pathOf(row) {
            const index = this.folderRows.findIndex((item) => item.id === row.id);
            const path = [];
            let level = row.level;

            for (let i = index - 1; i >= 0 && level > 0; i--) {
                if (this.folderRows[i].level === level - 1) {
                    path.unshift(this.folderRows[i].id);
                    level--;
                }
            }

            return path;
        },
        rowLabel(row) {
            if (row.title) {
                return row.title;
            }

            // The export root often has no title of its own.
            return row.parentId ? '(untitled)' : 'Root';
        },
        linksUrl(row) {
            const path = this.pathOf(row);
            let url = `/Imports/FolderLinks?code=${encodeURIComponent(this.code)}&folderId=${row.id}`;

            if (path.length > 0) {
                url += `&path=${path.join(',')}`;
            }

            return url;
        },
        askDeleteFolder(row) {
            const label = row.title || `#${row.id}`;

            this.pendingDelete = { kind: 'folders', id: row.id };
            this.confirm.title = 'Delete folder';
            this.confirm.message = `Delete folder "${label}" with all nested folders and bookmarks? `
                + 'Their descriptions will be removed if nobody else references them.';
            this.confirm.busy = false;
            this.confirm.visible = true;
        },
        askDeleteBookmark() {
            if (!this.selected) {
                return;
            }

            const label = this.selected.title || this.selected.url || `#${this.selected.id}`;

            this.pendingDelete = { kind: 'bookmarks', id: this.selected.id };
            this.confirm.title = 'Delete bookmark';
            this.confirm.message = `Delete bookmark "${label}"? `
                + 'Its description will be removed if no other bookmark references it.';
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
                const kind = this.pendingDelete.kind;
                this.pendingDelete = null;

                if (kind === 'folders') {
                    await this.reloadFolders();
                    return;
                }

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
    },
}).mount('#app');
