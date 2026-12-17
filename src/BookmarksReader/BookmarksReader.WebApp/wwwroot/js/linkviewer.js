// Shared link preview: description and transcript of one bookmark.
// Both the whole-import links table and the folder links table use this mixin and _LinkViewer.

window.linkViewerMixin = {
    data() {
        return {
            viewer: {
                visible: false,
                loading: false,
                error: null,
                title: '',
                url: '',
                descriptionStatus: null,
                descriptionIsSuccess: null,
                descriptionResultJson: null,
                descriptionErrorsJson: null,
                transcriptLoading: false,
                transcriptError: null,
                transcript: null,
            },
        };
    },
    computed: {
        descriptionPage() {
            if (!this.viewer.descriptionResultJson) {
                return null;
            }

            try {
                const value = JSON.parse(this.viewer.descriptionResultJson);
                return value && typeof value.html === 'string' ? value : null;
            } catch (error) {
                return null;
            }
        },
    },
    mounted() {
        window.addEventListener('keydown', this.onViewerKeydown);
    },
    beforeUnmount() {
        window.removeEventListener('keydown', this.onViewerKeydown);
    },
    methods: {
        openViewer(row) {
            if (!row) {
                return;
            }

            this.viewer = {
                visible: true,
                loading: true,
                error: null,
                title: row.title || '',
                url: row.url || '',
                descriptionStatus: row.descriptionStatus ?? null,
                descriptionIsSuccess: row.descriptionIsSuccess ?? null,
                descriptionResultJson: null,
                descriptionErrorsJson: null,
                transcriptLoading: true,
                transcriptError: null,
                transcript: null,
            };

            this.loadViewerBookmark(row.id);
            this.loadViewerTranscript(row.id);
        },
        async loadViewerBookmark(bookmarkId) {
            try {
                const bookmark = await appApi.get(`/gateway/bookmarks/${bookmarkId}`);

                this.viewer.title = bookmark.title || this.viewer.title;
                this.viewer.url = bookmark.url || this.viewer.url;
                this.viewer.descriptionStatus = bookmark.descriptionStatus;
                this.viewer.descriptionIsSuccess = bookmark.descriptionIsSuccess;
                this.viewer.descriptionResultJson = bookmark.descriptionResultJson;
                this.viewer.descriptionErrorsJson = bookmark.descriptionErrorsJson;
            } catch (error) {
                this.viewer.error = error.message;
            } finally {
                this.viewer.loading = false;
            }
        },
        async loadViewerTranscript(bookmarkId) {
            try {
                this.viewer.transcript = await appApi.get(`/gateway/bookmarks/${bookmarkId}/transcript`);
            } catch (error) {
                // 404 simply means no transcript was captured for this video yet.
                if (error.status !== 404) {
                    this.viewer.transcriptError = error.message;
                }
            } finally {
                this.viewer.transcriptLoading = false;
            }
        },
        closeViewer() {
            this.viewer.visible = false;
        },
        onViewerKeydown(event) {
            if (event.key === 'Escape' && this.viewer.visible) {
                this.closeViewer();
            }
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
        descriptionClass(row) {
            if (!row || !row.descriptionStatus) {
                return 'bg-secondary';
            }

            if (row.descriptionStatus !== 'Processed') {
                return 'bg-warning text-dark';
            }

            return row.descriptionIsSuccess === true ? 'bg-success' : 'bg-danger';
        },
        transcriptClass(row) {
            switch (row && row.transcriptStatus) {
                case 'Collected':
                    return 'bg-success';
                case 'Unavailable':
                    return 'bg-warning text-dark';
                default:
                    return 'bg-secondary';
            }
        },
        transcriptLabel(row) {
            switch (row && row.transcriptStatus) {
                case 'Collected':
                    return 'available';
                case 'Unavailable':
                    return 'unavailable';
                default:
                    return 'none';
            }
        },
        unavailableMessage(transcript) {
            const text = (transcript && transcript.text) || '';
            const prefix = 'ERROR:::';

            return text.startsWith(prefix) ? text.slice(prefix.length).trim() : text;
        },
        languageLabel(value) {
            const label = (value || '').replace(/\s+/g, ' ').trim();
            return label && label.length <= 60 ? label : null;
        },
        formatCapturedAt(value) {
            return value ? new Date(value).toLocaleString() : '—';
        },
    },
};
