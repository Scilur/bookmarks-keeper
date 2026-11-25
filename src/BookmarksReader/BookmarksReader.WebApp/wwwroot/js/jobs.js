const { createApp } = Vue;

createApp({
    data() {
        return {
            status: null,
            error: null,
            busy: false,
            timer: null,
        };
    },
    computed: {
        canStart() {
            return !this.status || (this.status.state !== 'Running' && this.status.state !== 'Stopping');
        },
        canStop() {
            return this.status && this.status.state === 'Running';
        },
        stateClass() {
            switch (this.status && this.status.state) {
                case 'Running':
                    return 'bg-success';
                case 'Stopping':
                    return 'bg-warning text-dark';
                case 'Faulted':
                    return 'bg-danger';
                default:
                    return 'bg-secondary';
            }
        },
    },
    async mounted() {
        await this.load();
        this.timer = window.setInterval(() => this.load(), 2000);
    },
    beforeUnmount() {
        window.clearInterval(this.timer);
    },
    methods: {
        async load() {
            try {
                this.status = await appApi.get('/gateway/jobs');
                this.error = null;
            } catch (error) {
                this.error = error.message;
            }
        },
        async start() {
            await this.run('start');
        },
        async stop() {
            await this.run('stop');
        },
        async run(action) {
            this.busy = true;
            this.error = null;

            try {
                this.status = await appApi.request(`/gateway/jobs/descriptions/${action}`, { method: 'POST' });
            } catch (error) {
                this.error = error.message;
            } finally {
                this.busy = false;
                await this.load();
            }
        },
        format(value) {
            return value ? new Date(value).toLocaleString() : '—';
        },
    },
}).mount('#app');
