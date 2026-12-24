const { createApp } = Vue;

createApp({
    data() {
        return {
            form: { min: 1, max: 5, maxChannel: 500, maxPlaylist: 500 },
            current: { min: 1, max: 5, maxChannel: 500, maxPlaylist: 500 },
            file: '',
            loading: false,
            busy: false,
            error: null,
            message: null,
        };
    },
    computed: {
        validation() {
            const min = Number(this.form.min);
            const max = Number(this.form.max);

            if (!Number.isFinite(min) || this.form.min === '' ) {
                return 'Enter the minimum delay.';
            }

            if (!Number.isFinite(max) || this.form.max === '') {
                return 'Enter the maximum delay.';
            }

            if (min < 0) {
                return 'The minimum delay cannot be negative.';
            }

            if (max < min) {
                return 'The maximum delay must be greater than or equal to the minimum.';
            }

            if (max > 600) {
                return 'The maximum delay must not exceed 600 seconds.';
            }

            const channelLimit = this.parseLimit(this.form.maxChannel);
            if (channelLimit === null) {
                return 'Enter the channel video limit as a whole number greater than or equal to 0.';
            }

            if (channelLimit > 100000) {
                return 'The channel video limit must not exceed 100,000.';
            }

            const playlistLimit = this.parseLimit(this.form.maxPlaylist);
            if (playlistLimit === null) {
                return 'Enter the playlist video limit as a whole number greater than or equal to 0.';
            }

            if (playlistLimit > 100000) {
                return 'The playlist video limit must not exceed 100,000.';
            }

            return null;
        },
    },
    async mounted() {
        await this.load();
    },
    methods: {
        async load() {
            this.loading = true;
            this.error = null;
            this.message = null;

            try {
                const data = await appApi.get('/gateway/settings');
                const youtube = data.youtube || {};

                this.current = this.toView(youtube);
                this.form = this.toView(youtube);
                this.file = data.file || '';
            } catch (error) {
                this.error = error.message;
            } finally {
                this.loading = false;
            }
        },
        async save() {
            if (this.validation) {
                return;
            }

            this.busy = true;
            this.error = null;
            this.message = null;

            try {
                const data = await appApi.send('/gateway/settings', 'PUT', {
                    youtube: {
                        delayMinSeconds: Number(this.form.min),
                        delayMaxSeconds: Number(this.form.max),
                        maxChannelVideos: this.parseLimit(this.form.maxChannel),
                        maxPlaylistVideos: this.parseLimit(this.form.maxPlaylist),
                    },
                });

                const youtube = data.youtube || {};
                this.current = this.toView(youtube);
                this.form = this.toView(youtube);
                this.file = data.file || this.file;
                this.message = 'Settings saved. They apply to the next processing run.';
            } catch (error) {
                this.error = error.message;
            } finally {
                this.busy = false;
            }
        },
        clearMessages() {
            this.message = null;
            this.error = null;
        },
        resetDefaults() {
            this.form = { min: 1, max: 5, maxChannel: 500, maxPlaylist: 500 };
            this.message = null;
            this.error = null;
        },
        parseLimit(value) {
            if (value === '' || value === null || value === undefined) {
                return null;
            }

            const number = Number(value);

            return Number.isInteger(number) && number >= 0 ? number : null;
        },
        toView(youtube) {
            return {
                min: youtube.delayMinSeconds,
                max: youtube.delayMaxSeconds,
                maxChannel: youtube.maxChannelVideos ?? 500,
                maxPlaylist: youtube.maxPlaylistVideos ?? 500,
            };
        },
    },
}).mount('#app');
