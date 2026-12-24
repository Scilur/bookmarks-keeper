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
                descriptionId: null,
                descriptionStatus: null,
                descriptionIsSuccess: null,
                descriptionResultJson: null,
                descriptionErrorsJson: null,
                videos: [],
                videosLoading: false,
                videosError: null,
                activeVideoId: null,
                activeTranscript: { loading: false, error: null, transcript: null },
                transcriptLoading: false,
                transcriptError: null,
                transcript: null,
            },
        };
    },
    computed: {
        descriptionPage() {
            const value = this.parseDescriptionJson(this.viewer.descriptionResultJson);
            return value && typeof value.html === 'string' ? value : null;
        },
        descriptionCollection() {
            const value = this.parseDescriptionJson(this.viewer.descriptionResultJson);

            if (value && (value.kind === 'playlist' || value.kind === 'channel') && Array.isArray(value.videos)) {
                return value;
            }

            return null;
        },
        collectionVideos() {
            const collection = this.descriptionCollection;

            if (!collection) {
                return [];
            }

            const children = new Map((this.viewer.videos || []).map((row) => [row.videoId, row]));

            return collection.videos.map((video, index) => {
                const child = children.get(video.videoId);

                return {
                    ...video,
                    position: child && typeof child.position === 'number' ? child.position : index,
                    transcriptStatus: child ? child.transcriptStatus : null,
                };
            });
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
                descriptionId: row.descriptionId ?? null,
                descriptionStatus: row.descriptionStatus ?? null,
                descriptionIsSuccess: row.descriptionIsSuccess ?? null,
                descriptionResultJson: null,
                descriptionErrorsJson: null,
                videos: [],
                videosLoading: false,
                videosError: null,
                activeVideoId: null,
                activeTranscript: { loading: false, error: null, transcript: null },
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
                this.viewer.descriptionId = bookmark.descriptionId ?? this.viewer.descriptionId;
                this.viewer.descriptionStatus = bookmark.descriptionStatus;
                this.viewer.descriptionIsSuccess = bookmark.descriptionIsSuccess;
                this.viewer.descriptionResultJson = bookmark.descriptionResultJson;
                this.viewer.descriptionErrorsJson = bookmark.descriptionErrorsJson;

                if (this.descriptionCollection) {
                    await this.loadViewerVideos(this.viewer.descriptionId);
                }
            } catch (error) {
                this.viewer.error = error.message;
            } finally {
                this.viewer.loading = false;
            }
        },
        async loadViewerVideos(descriptionId) {
            if (!descriptionId) {
                return;
            }

            this.viewer.videosLoading = true;
            this.viewer.videosError = null;

            try {
                const videos = await appApi.get(`/gateway/descriptions/${descriptionId}/videos`);
                this.viewer.videos = Array.isArray(videos) ? videos : [];
            } catch (error) {
                this.viewer.videosError = error.message;
            } finally {
                this.viewer.videosLoading = false;
            }
        },
        async toggleTranscript(video) {
            if (!video || !video.videoId) {
                return;
            }

            if (this.viewer.activeVideoId === video.videoId) {
                this.viewer.activeVideoId = null;
                return;
            }

            this.viewer.activeVideoId = video.videoId;
            this.viewer.activeTranscript = { loading: true, error: null, transcript: null };

            try {
                const transcript = await appApi.get(`/gateway/transcripts/${encodeURIComponent(video.videoId)}`);

                if (this.viewer.activeVideoId !== video.videoId) {
                    return;
                }

                this.viewer.activeTranscript.transcript = transcript;

                const child = (this.viewer.videos || []).find((row) => row.videoId === video.videoId);
                if (child) {
                    child.transcriptStatus = transcript.status || 'Collected';
                }
            } catch (error) {
                if (this.viewer.activeVideoId !== video.videoId) {
                    return;
                }

                // 404 simply means no transcript was captured for this video yet.
                if (error.status !== 404) {
                    this.viewer.activeTranscript.error = error.message;
                }
            } finally {
                if (this.viewer.activeVideoId === video.videoId) {
                    this.viewer.activeTranscript.loading = false;
                }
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
        parseDescriptionJson(value) {
            if (!value) {
                return null;
            }

            try {
                const parsed = JSON.parse(value);
                return parsed && typeof parsed === 'object' ? parsed : null;
            } catch (error) {
                return null;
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
        transcriptStatusBadge(status) {
            switch (status) {
                case 'Collected':
                    return 'bg-success';
                case 'Unavailable':
                    return 'bg-warning text-dark';
                default:
                    return 'bg-secondary';
            }
        },
        transcriptStatusLabel(status) {
            switch (status) {
                case 'Collected':
                    return 'transcript available';
                case 'Unavailable':
                    return 'no transcript';
                default:
                    return 'transcript none';
            }
        },
        formatDuration(value) {
            if (!value) {
                return null;
            }

            const match = /^PT(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?$/.exec(value);
            if (!match) {
                return value;
            }

            const hours = Number(match[1] || 0);
            const minutes = Number(match[2] || 0);
            const seconds = Number(match[3] || 0);

            if (hours > 0) {
                return `${hours}:${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`;
            }

            return `${minutes}:${String(seconds).padStart(2, '0')}`;
        },
        formatCount(value) {
            return typeof value === 'number' ? value.toLocaleString() : null;
        },
        formatDate(value) {
            if (!value) {
                return null;
            }

            const date = new Date(value);
            return Number.isNaN(date.getTime()) ? null : date.toLocaleDateString();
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
