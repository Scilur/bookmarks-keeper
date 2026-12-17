const { createApp } = Vue;

createApp({
    data() {
        return {
            form: { min: 1, max: 5 },
            current: { min: 1, max: 5 },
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

                this.current = { min: youtube.delayMinSeconds, max: youtube.delayMaxSeconds };
                this.form = { min: youtube.delayMinSeconds, max: youtube.delayMaxSeconds };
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
                    },
                });

                const youtube = data.youtube || {};
                this.current = { min: youtube.delayMinSeconds, max: youtube.delayMaxSeconds };
                this.form = { min: youtube.delayMinSeconds, max: youtube.delayMaxSeconds };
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
            this.form = { min: 1, max: 5 };
            this.message = null;
            this.error = null;
        },
    },
}).mount('#app');
