const { createApp } = Vue;

createApp({
    data() {
        return {
            jobTypes: [],
            imports: [],
            activeJobs: [],
            history: [],
            work: [],
            selectedType: '',
            selectedCode: '',
            error: null,
            busy: false,
            connected: false,
            connection: null,
            now: Date.now(),
            clockTimer: null,
            historyTimer: null,
            confirm: { visible: false, title: '', message: '', label: 'Confirm', variant: 'danger', busy: false, action: null },
        };
    },
    computed: {
        selectedTypeInfo() {
            return this.jobTypes.find((type) => type.id === this.selectedType) || null;
        },
        scopeWork() {
            return this.work.find((item) => (item.code || '') === this.selectedCode) ||
                { pending: 0, failed: 0, transcriptPending: 0, transcriptDone: 0 };
        },
        isTranscriptJob() {
            return this.selectedType === 'transcripts';
        },
        transcriptPending() {
            return this.scopeWork.transcriptPending || 0;
        },
        transcriptDone() {
            return this.scopeWork.transcriptDone || 0;
        },
        pendingCount() {
            return this.isTranscriptJob ? this.transcriptPending : (this.scopeWork.pending || 0);
        },
        failedCount() {
            return this.scopeWork.failed || 0;
        },
        activeForType() {
            return this.activeJobs.some((job) => job.jobType === this.selectedType);
        },
        activeForScope() {
            return this.activeJobs.some((job) =>
                job.jobType === this.selectedType && (job.documentCode || '') === this.selectedCode);
        },
        canStart() {
            return !!this.selectedType && this.pendingCount > 0 && !this.activeForScope;
        },
    },
    async mounted() {
        await this.loadTypes();
        await this.loadImports();
        await this.loadActive();
        await this.loadHistory();
        await this.loadWork();
        await this.connect();

        this.clockTimer = window.setInterval(() => { this.now = Date.now(); }, 1000);
        // Safety net only: the live feed pushes every change, the poll covers a lost connection.
        this.historyTimer = window.setInterval(() => {
            if (!this.connected) {
                this.loadActive();
                this.loadHistory();
                this.loadWork();
            }
        }, 15000);
    },
    beforeUnmount() {
        window.clearInterval(this.clockTimer);
        window.clearInterval(this.historyTimer);

        if (this.connection) {
            this.connection.stop();
        }
    },
    methods: {
        async loadTypes() {
            try {
                this.jobTypes = await appApi.get('/gateway/jobs/types');

                if (!this.selectedType && this.jobTypes.length > 0) {
                    this.selectedType = this.jobTypes[0].id;
                }
            } catch (error) {
                this.error = error.message;
            }
        },
        async loadImports() {
            try {
                this.imports = await appApi.get('/gateway/imports');
            } catch (error) {
                this.error = error.message;
            }
        },
        async loadActive() {
            try {
                this.activeJobs = await appApi.get('/gateway/jobs');
            } catch (error) {
                this.error = error.message;
            }
        },
        async loadHistory() {
            try {
                this.history = await appApi.get('/gateway/jobs/history?take=100');
            } catch (error) {
                this.error = error.message;
            }
        },
        async loadWork() {
            try {
                this.work = await appApi.get('/gateway/jobs/work');
            } catch (error) {
                this.error = error.message;
            }
        },
        async connect() {
            if (!window.signalR) {
                this.error = 'The live update client could not be loaded; the page falls back to polling.';
                return;
            }

            const connection = new signalR.HubConnectionBuilder()
                .withUrl('/hubs/jobs')
                .withAutomaticReconnect([0, 1000, 2000, 5000, 10000, 30000])
                .build();

            connection.on('jobs', (payload) => {
                try {
                    this.activeJobs = JSON.parse(payload);
                } catch (error) {
                    this.error = 'Unexpected job update received.';
                }
            });

            connection.on('history', () => {
                // A run may have finished: keep the active list, the history and the queue sizes in sync.
                this.loadActive();
                this.loadHistory();
                this.loadWork();
            });

            connection.onreconnected(() => {
                this.connected = true;
                this.loadActive();
                this.loadHistory();
                this.loadWork();
            });

            connection.onclose(() => {
                this.connected = false;
            });

            try {
                await connection.start();
                this.connection = connection;
                this.connected = true;
            } catch (error) {
                this.connected = false;
                this.error = 'Live updates are unavailable; the page refreshes every 15 seconds instead.';
            }
        },
        async start(mode) {
            const code = this.selectedCode || null;

            if (mode !== 'pending' && !code) {
                this.error = 'Choose an import for a restart.';
                return;
            }

            this.busy = true;
            this.error = null;

            try {
                await appApi.send('/gateway/jobs', 'POST', {
                    type: this.selectedType,
                    code,
                    mode,
                });

                await this.loadActive();
                await this.loadHistory();
                await this.loadWork();
            } catch (error) {
                this.error = error.message;
            } finally {
                this.busy = false;
            }
        },
        askRestart(mode) {
            if (!this.selectedCode) {
                this.error = 'Choose an import for a restart.';
                return;
            }

            if (mode === 'all') {
                this.openConfirm({
                    title: 'Reprocess all records',
                    message: `Every record of "${this.selectedCode}" will be collected again, including the ones that already succeeded.`,
                    label: 'Reprocess',
                    variant: 'primary',
                    action: () => this.start('all'),
                });
                return;
            }

            this.openConfirm({
                title: 'Retry failed records',
                message: `Only the records of "${this.selectedCode}" whose last attempt failed will be collected again.`,
                label: 'Retry',
                variant: 'warning',
                action: () => this.start('failed'),
            });
        },
        async stop(job) {
            this.busy = true;
            this.error = null;

            try {
                await appApi.request(`/gateway/jobs/${job.runId}/stop`, { method: 'POST' });
            } catch (error) {
                // The run may have finished a moment before the click; that is not a failure.
                if (error.status !== 404) {
                    this.error = error.message;
                }
            } finally {
                await this.loadActive();
                await this.loadHistory();
                await this.loadWork();
                this.busy = false;
            }
        },
        askStopAll() {
            if (this.activeJobs.length === 0) {
                return;
            }

            this.openConfirm({
                title: 'Stop all jobs',
                message: `Stop ${this.activeJobs.length} running job(s)? Processed results are kept and the current record returns to the queue.`,
                label: 'Stop all',
                variant: 'danger',
                action: async () => {
                    for (const job of this.activeJobs.slice()) {
                        try {
                            await appApi.request(`/gateway/jobs/${job.runId}/stop`, { method: 'POST' });
                        } catch (error) {
                            // Already finished between the refresh and the click.
                            if (error.status !== 404) {
                                throw error;
                            }
                        }
                    }

                    await this.loadActive();
                    await this.loadHistory();
                },
            });
        },
        askDeleteRun(run) {
            this.openConfirm({
                title: 'Delete run',
                message: `Remove run #${run.id} (${run.documentCode || 'all imports'}, ${run.status}) from the history?`,
                label: 'Delete',
                variant: 'danger',
                action: async () => {
                    await appApi.request(`/gateway/jobs/history/${run.id}`, { method: 'DELETE' });
                    await this.loadHistory();
                },
            });
        },
        askClearHistory() {
            this.openConfirm({
                title: 'Clear history',
                message: 'Remove every finished run from the history? Running jobs are kept.',
                label: 'Clear',
                variant: 'danger',
                action: async () => {
                    await appApi.request('/gateway/jobs/history', { method: 'DELETE' });
                    await this.loadHistory();
                },
            });
        },
        openConfirm(options) {
            this.confirm = {
                visible: true,
                title: options.title,
                message: options.message,
                label: options.label || 'Confirm',
                variant: options.variant || 'danger',
                busy: false,
                action: options.action,
            };
        },
        cancelConfirm() {
            if (this.confirm.busy) {
                return;
            }

            this.confirm.visible = false;
            this.confirm.action = null;
        },
        async runConfirm() {
            const action = this.confirm.action;

            if (!action) {
                this.confirm.visible = false;
                return;
            }

            this.confirm.busy = true;
            this.error = null;

            try {
                await action();
                this.confirm.visible = false;
                this.confirm.action = null;
            } catch (error) {
                this.error = error.message;
                this.confirm.visible = false;
            } finally {
                this.confirm.busy = false;
            }
        },
        isTranscriptJobRow(job) {
            return !!job && job.jobType === 'transcripts';
        },
        jobTypeName(id) {
            const type = this.jobTypes.find((item) => item.id === id);
            return type ? type.name : id;
        },
        modeName(mode) {
            switch (mode) {
                case 'all':
                    return 'reprocess all';
                case 'failed':
                    return 'retry failed';
                default:
                    return 'new only';
            }
        },
        percent(job) {
            if (!job.total) {
                return job.completed > 0 ? 100 : 0;
            }

            return Math.min(100, Math.round((job.completed * 100) / job.total));
        },
        statusClass(status) {
            switch (status) {
                case 'Running':
                    return 'bg-success';
                case 'Stopping':
                    return 'bg-warning text-dark';
                case 'Completed':
                    return 'bg-primary';
                case 'Stopped':
                    return 'bg-secondary';
                case 'Interrupted':
                    return 'bg-warning text-dark';
                case 'Failed':
                    return 'bg-danger';
                default:
                    return 'bg-secondary';
            }
        },
        format(value) {
            return value ? new Date(value).toLocaleString() : '—';
        },
        duration(run) {
            if (!run.finishedAt) {
                return '—';
            }

            const seconds = Math.round((new Date(run.finishedAt) - new Date(run.startedAt)) / 1000);
            return this.humanSeconds(seconds);
        },
        elapsed(job) {
            const seconds = Math.max(0, Math.round((this.now - new Date(job.startedAt).getTime()) / 1000));
            return this.humanSeconds(seconds);
        },
        humanSeconds(seconds) {
            if (seconds < 0) {
                return '—';
            }

            if (seconds < 60) {
                return `${seconds}s`;
            }

            const minutes = Math.floor(seconds / 60);
            const rest = seconds % 60;
            return minutes < 60 ? `${minutes}m ${rest}s` : `${Math.floor(minutes / 60)}h ${minutes % 60}m`;
        },
        speed(job) {
            const seconds = Math.max(1, Math.round((this.now - new Date(job.startedAt).getTime()) / 1000));
            const perMinute = (job.completed * 60) / seconds;

            if (perMinute >= 1) {
                return `${perMinute.toFixed(1)} records/min`;
            }

            return `${(seconds / Math.max(1, job.completed)).toFixed(1)} s/record`;
        },
    },
}).mount('#app');
