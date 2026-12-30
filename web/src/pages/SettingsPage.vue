<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue';
import { useRouter } from 'vue-router';
import { get, post, put, type Connection, type Entries, type FlightSettings, type TestResult } from '../api';
import SiteFooter from '../components/SiteFooter.vue';
import UpdateCard from '../components/UpdateCard.vue';
import { session } from '../session';
import { message } from '../text';

const router = useRouter();
const entries = ref<Entries | null>(null);
const flight = reactive<FlightSettings>({ floor: 25, coldFloor: true, returnHeight: 100, minHeadwind: 7 });
const light = reactive<Record<string, boolean>>({});
/** As loaded: only what somebody has changed here is sent, others may have changed the rest meanwhile */
let loaded: { flight: FlightSettings; light: Record<string, boolean> } | null = null;
const connection = ref<Connection | null>(null);
const keys = reactive({ uavBosKey: '', diaryToken: '' });
const password = reactive({ old: '', password: '' });
const status = reactive<Record<string, { text: string; failed: boolean }>>({});
const tests = ref<TestResult[] | null>(null);
const testing = ref(false);
const heavy = computed(() => entries.value?.drones.filter(drone => drone.type === 'M300') ?? []);

const changes = () => ({
    flight: Object.fromEntries(Object.entries(flight).filter(([name, value]) => value !== loaded?.flight[name as keyof FlightSettings])),
    light: Object.fromEntries(Object.entries(light).filter(([id, value]) => value !== loaded?.light[id]))
});

/** Fields that somebody is just changing here stay */
async function loadFlight() {
    const mine = loaded ? changes() : { flight: {}, light: {} };
    entries.value = await get<Entries>('/entries');
    loaded = { flight: { ...entries.value.flight }, light: Object.fromEntries(heavy.value.map(drone => [drone.id, drone.light])) };
    Object.assign(flight, loaded.flight, mine.flight);
    Object.assign(light, loaded.light, mine.light);
}
async function load() {
    try {
        [, connection.value] = await Promise.all([loadFlight(), get<Connection>('/connection')]);
    } catch (error) {
        status.page = { text: message(error), failed: true };
    }
}
const refresh = () => { if (!document.hidden && loaded) loadFlight().catch(() => { /* saving will tell */ }); };
onMounted(() => {
    void load();
    document.addEventListener('visibilitychange', refresh);
});
onBeforeUnmount(() => document.removeEventListener('visibilitychange', refresh));

async function save(section: string, run: () => Promise<unknown>, text = 'Gespeichert.') {
    status[section] = { text: 'Wird gespeichert…', failed: false };
    try {
        await run();
        status[section] = { text, failed: false };
        return true;
    } catch (error) {
        status[section] = { text: message(error), failed: true };
        return false;
    }
}
async function saveFlight() {
    const mine = changes();
    if (!Object.keys(mine.flight).length && !Object.keys(mine.light).length) {
        status.flight = { text: 'Nichts geändert.', failed: false };
        return;
    }
    await save('flight', async () => {
        await put('/flight', { ...mine.flight, lightPayload: mine.light });
        // From now on these are no longer changes, also if the next answer gets lost
        Object.assign(loaded!.flight, mine.flight);
        Object.assign(loaded!.light, mine.light);
        await loadFlight();
    }, 'Gespeichert, gilt sofort für alle.');
}

async function saveConnection(section: 'uavbos' | 'diary' | 'place') {
    const { uavBosUrl, diaryUrl, diaryEntries, place } = connection.value!;
    const body = section === 'uavbos' ? { uavBosUrl, uavBosKey: keys.uavBosKey } : section === 'diary' ? { diaryUrl, diaryToken: keys.diaryToken, diaryEntries } : { place };
    if (!await save(section, () => put('/connection', body))) return;
    // What was typed into the other sections stays
    const now = await get<Connection>('/connection');
    const { hasUavBosKey, hasDiaryToken, diaryProblem } = now;
    const own = section === 'uavbos' ? { uavBosUrl: now.uavBosUrl } : section === 'diary' ? { diaryUrl: now.diaryUrl, diaryEntries: now.diaryEntries } : { place: now.place };
    if (section === 'uavbos') keys.uavBosKey = '';
    if (section === 'diary') keys.diaryToken = '';
    Object.assign(connection.value!, { hasUavBosKey, hasDiaryToken, diaryProblem }, own);
    if (section !== 'place') await test();
}
async function test() {
    testing.value = true;
    try {
        tests.value = await post<TestResult[]>('/connection/test');
    } catch (error) {
        tests.value = [{ name: 'Prüfung', ok: false, text: message(error) }];
    } finally {
        testing.value = false;
    }
}
const savePassword = async () => {
    if (await save('password', () => put('/password', password), 'Geändert. Alle anderen Geräte müssen sich neu anmelden.')) Object.assign(password, { old: '', password: '' });
};
async function logOut() {
    await post('/logout');
    session.loggedIn = false;
    await router.push('/anmelden');
}

const isDark = ref(document.documentElement.dataset.theme ? document.documentElement.dataset.theme === 'dark' : window.matchMedia('(prefers-color-scheme: dark)').matches);
function toggleTheme() {
    isDark.value = !isDark.value;
    document.documentElement.dataset.theme = isDark.value ? 'dark' : 'light';
    try { localStorage.setItem('theme', isDark.value ? 'dark' : 'light'); } catch { /* only not remembered */ }
}
</script>

<template>
    <main class="page settings">
        <h1>Einstellungen</h1>
        <UpdateCard />
        <p v-if="status.page" class="note note-stop" role="alert">{{ status.page.text }}</p>

        <form v-if="entries" class="card pad stack" @submit.prevent="saveFlight">
            <h2>Rechnung</h2>
            <div class="cols">
                <div class="field"><label for="floor">Mindestakku bei der Landung, %</label><input id="floor" v-model.number="flight.floor" type="number" min="20" max="60" step="1" inputmode="numeric" required></div>
                <div class="field"><label for="returnHeight">Rückkehrhöhe laut DJI Pilot, m</label><input id="returnHeight" v-model.number="flight.returnHeight" type="number" min="20" max="200" step="5" inputmode="numeric" required></div>
                <div class="field"><label for="minHeadwind">Mindestens angenommener Gegenwind, m/s</label><input id="minHeadwind" v-model.number="flight.minHeadwind" type="number" min="5" max="15" step="1" inputmode="numeric" required></div>
            </div>
            <label class="check"><input v-model="flight.coldFloor" type="checkbox"> Bei Kälte mehr Mindestakku</label>
            <label v-for="drone in heavy" :key="drone.id" class="check"><input v-model="light[drone.id]" type="checkbox"> {{ drone.name }}: Zuladung höchstens 700 g</label>
            <div class="actions">
                <button type="submit" class="btn btn-primary">Speichern</button>
                <p v-if="status.flight" :class="status.flight.failed ? 'note note-stop' : 'hint'" role="status">{{ status.flight.text }}</p>
            </div>
        </form>

        <template v-if="connection && !connection.isDemo">
            <form class="card pad stack" @submit.prevent="saveConnection('uavbos')">
                <h2>UAV-BOS</h2>
                <p class="sub">Von hier kommen Drohnen, Messwerte und Flüge. Der Key braucht devices:read, telemetry:read und flightbooks:read. Für die Umkehrgrenze auf der Karte einer Mission zusätzlich missions:read und map_elements:write.</p>
                <div class="field"><label for="uavbos-url">Adresse der API</label><input id="uavbos-url" v-model="connection.uavBosUrl" type="text" inputmode="url" placeholder="https://customer-api.uav-bos.de" autocomplete="off" required></div>
                <div class="field"><label for="uavbos-key">API-Key</label><input id="uavbos-key" v-model="keys.uavBosKey" type="password" autocomplete="off" :required="!connection.hasUavBosKey" :placeholder="connection.hasUavBosKey ? 'ist eingetragen, nur zum Ändern ausfüllen' : ''"></div>
                <div class="actions">
                    <button type="submit" class="btn btn-primary">Speichern und prüfen</button>
                    <p v-if="status.uavbos" :class="status.uavbos.failed ? 'note note-stop' : 'hint'" role="status">{{ status.uavbos.text }}</p>
                </div>
            </form>
            <form class="card pad stack" @submit.prevent="saveConnection('diary')">
                <h2>Einsatztagebuch</h2>
                <p class="sub">Freiwillig. Hinweise zur Umkehr erscheinen im laufenden Einsatz und auf dem Lagemonitor, und die Akkunummern werden aus den Einträgen beim Start gelernt. Das Token zeigt das Einsatztagebuch in der Verwaltung.</p>
                <div class="field"><label for="diary-url">Adresse</label><input id="diary-url" v-model="connection.diaryUrl" type="text" inputmode="url" placeholder="https://einsatztagebuch.example.de" autocomplete="off"></div>
                <div class="field"><label for="diary-token">Token</label><input id="diary-token" v-model="keys.diaryToken" type="password" autocomplete="off" :placeholder="connection.hasDiaryToken ? 'ist eingetragen, nur zum Ändern ausfüllen' : ''"></div>
                <label class="check"><input v-model="connection.diaryEntries" type="checkbox"> „Jetzt umkehren“ auch ins Protokoll des Einsatzes schreiben</label>
                <p v-if="connection.diaryProblem" class="note note-stop">{{ connection.diaryProblem }}</p>
                <div class="actions">
                    <button type="submit" class="btn btn-primary">Speichern und prüfen</button>
                    <p v-if="status.diary" :class="status.diary.failed ? 'note note-stop' : 'hint'" role="status">{{ status.diary.text }}</p>
                </div>
            </form>
            <section v-if="testing || tests" class="card pad stack" aria-live="polite">
                <h2>Prüfung der Verbindungen</h2>
                <p v-if="testing" class="hint">Wird geprüft…</p>
                <ul v-else class="tests"><li v-for="test in tests" :key="test.name"><span :class="`state ${test.ok ? 'state-ok' : 'state-stop'}`">{{ test.ok ? 'in Ordnung' : 'Fehler' }}</span> <strong>{{ test.name }}:</strong> {{ test.text }}</li></ul>
            </section>
        </template>
        <form v-if="connection" class="card pad stack" @submit.prevent="saveConnection('place')">
            <h2>Üblicher Standort</h2>
            <p class="sub">Nur für den Wind vor dem ersten Flug. An Open-Meteo geht der Ort auf rund 10 km gerundet.</p>
            <div class="field"><label for="place">Breite und Länge</label><input id="place" v-model="connection.place" type="text" placeholder="54,13 8,86" autocomplete="off"></div>
            <div class="actions">
                <button type="submit" class="btn btn-primary">Speichern</button>
                <p v-if="status.place" :class="status.place.failed ? 'note note-stop' : 'hint'" role="status">{{ status.place.text }}</p>
            </div>
        </form>
        <form v-if="connection && !connection.isDemo" class="card pad stack" @submit.prevent="savePassword">
            <h2>Passwort der Einheit</h2>
            <input type="text" name="username" value="Einheit" autocomplete="username" hidden>
            <div class="cols">
                <div class="field"><label for="old">Bisheriges Passwort</label><input id="old" v-model="password.old" type="password" autocomplete="current-password" required></div>
                <div class="field"><label for="new">Neues Passwort</label><input id="new" v-model="password.password" type="password" autocomplete="new-password" minlength="8" required></div>
            </div>
            <div class="actions">
                <button type="submit" class="btn">Passwort ändern</button>
                <p v-if="status.password" :class="status.password.failed ? 'note note-stop' : 'hint'" role="status">{{ status.password.text }}</p>
            </div>
        </form>
        <div class="actions">
            <button type="button" class="btn" @click="toggleTheme">{{ isDark ? 'Helle Ansicht' : 'Dunkle Ansicht' }}</button>
            <button v-if="!session.demo" type="button" class="btn" @click="logOut">Abmelden</button>
            <span class="hint">Version {{ session.version }}</span>
        </div>
    </main>
    <SiteFooter />
</template>
