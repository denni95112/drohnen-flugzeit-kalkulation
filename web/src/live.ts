// Connection to the server: every second it sends what the display shows. All calculation is done there.
import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { computed, reactive, ref, shallowReactive } from 'vue';
import { logout, type DroneView, type Level, type LiveMessage, type MapMessage } from './api';
import { loadSession, session } from './session';

const SILENT = 4; // seconds without a message, then nothing on the screen counts any more
const DATA_AGE = 30;
const FAR = 500; // metres
const FORGET = 1800;

interface Mark { date: number; steady: number }
interface Known { view: DroneView; at: Mark }

const state = reactive({ message: null as LiveMessage | null, received: null as Mark | null });
/** Every drone as the server showed it last */
const known = shallowReactive(new Map<string, Known>());
const tick = ref(0);
export const maps = shallowReactive(new Map<string, MapMessage>());

// The clock of the device can be set back, the other one can stop while it sleeps: the larger time counts
const mark = (): Mark => ({ date: Date.now(), steady: performance.now() });
const since = (from: Mark) => Math.max(0, Date.now() - from.date, performance.now() - from.steady) / 1000;

export const latest = computed(() => state.message);

/** Seconds since the last message, null: there was none yet */
export const silence = computed(() => {
    void tick.value;
    return state.received ? since(state.received) : null;
});
export const isSilent = computed(() => silence.value !== null && silence.value > SILENT);

/** Without a statement of the server only alarms stay on the screen, everything else could be wrong by now */
function alone({ view, at }: Known, reason: string): DroneView {
    // The data was not new when the last message came
    const age = Math.round(view.age + since(at));
    const far = view.distance === null || view.distance > FAR;
    if (view.level === 'alarm') {
        return { ...view, age, title: view.state === 'noData' ? `Keine Daten seit ${age} s` : view.title, details: [`${reason} Daten ${age} s alt.`, ...view.details.filter(line => !line.startsWith('Daten '))] };
    }
    const alarm = age > DATA_AGE && far;
    return { ...view, age, state: 'noData', level: alarm ? 'alarm' : 'grey', title: `Keine Daten seit ${age} s`, value: alarm ? 'Im Zweifel umkehren' : 'Es gelten Controller und Umkehrkarte', details: [reason] };
}

/** The server has started again and has not read this drone yet: what was known before still counts */
const isUnread = (id: string) => !state.message!.looked.includes(id);

export const drones = computed<DroneView[]>(() => {
    void tick.value;
    if (!state.message) return [];
    if (isSilent.value) return [...known.values()].map(item => alone(item, 'Keine Verbindung zum Server.'));
    const shown = new Set(state.message.drones.map(drone => drone.id));
    const waiting = [...known.values()].filter(item => !shown.has(item.view.id)).map(item => alone(item, 'Der Server wurde neu gestartet und hat noch keine Daten.'));
    return [...state.message.drones, ...waiting].sort((a, b) => a.name.localeCompare(b.name, 'de'));
});

const RANK: Record<Level, number> = { alarm: 2, warning: 1, normal: 0, grey: 0 };
export const rank = (drone: DroneView) => RANK[drone.level];
export const alarms = computed(() => drones.value.filter(drone => drone.level === 'alarm'));
/** Short text for an alarm on other places than the panel */
export const alarmText = (drone: DroneView) => (drone.state === 'noData' ? 'Keine Daten, im Zweifel umkehren' : drone.title);

const connection = new HubConnectionBuilder().withUrl('/live-daten').configureLogging(LogLevel.None).build();
connection.serverTimeoutInMilliseconds = 10000;
let isFresh = false; // first message of this connection

connection.on('live', (message: LiveMessage) => {
    // The device was asleep: what is delivered now was waiting. Only a new connection tells the truth
    if (!isFresh && state.received && since(state.received) > SILENT) {
        void connection.stop();
        return;
    }
    isFresh = false;
    state.message = message;
    state.received = mark();
    for (const view of message.drones) known.set(view.id, { view, at: state.received });
    for (const [id, item] of known) {
        if (message.drones.some(drone => drone.id === id) || (isUnread(id) && since(item.at) + item.view.age < FORGET)) continue;
        known.delete(id);
        maps.delete(id);
    }
});
connection.on('map', (map: MapMessage) => maps.set(map.id, map));

let isWanted = false;

/** Tries again and again, also after hours without a connection */
async function connect(): Promise<void> {
    while (isWanted && connection.state === HubConnectionState.Disconnected) {
        try {
            isFresh = true;
            await connection.start();
        } catch {
            await loadSession().catch(() => { /* no connection */ });
            // The login has ended, for example with a new password. It looks the same as a dead server otherwise
            if (!session.loggedIn) {
                isWanted = false;
                logout();
                return;
            }
            await new Promise(done => setTimeout(done, 2000));
        }
    }
}
connection.onclose(connect);

let isTicking = false;
export function startLive() {
    if (isWanted) return;
    isWanted = true;
    void connect();
    if (isTicking) return;
    isTicking = true;
    setInterval(() => { tick.value++; }, 1000);
    document.addEventListener('visibilitychange', () => { tick.value++; });
}
