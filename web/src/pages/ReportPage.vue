<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, reactive, ref } from 'vue';
import { get, post, put, type Report } from '../api';
import { clock, day, distance, message, number } from '../text';

const report = ref<Report | null>(null);
const problem = ref('');
const reasons = reactive<Record<string, string>>({});
const battery = reactive({ type: 'M30T', label: '', cycles: '' as number | '' });
const batteryStatus = ref('');
const names = reactive<Record<number, string>>({});
let timer = 0;

async function load() {
    clearTimeout(timer);
    try {
        report.value = await get<Report>('/report');
        problem.value = '';
    } catch (error) {
        problem.value = message(error);
    }
    // While flights are fetched the page fills up
    if (report.value?.progress.endsWith('…')) timer = window.setTimeout(load, 3000);
}
onMounted(load);
onBeforeUnmount(() => clearTimeout(timer));

async function change(run: () => Promise<unknown>) {
    try {
        await run();
        await load();
    } catch (error) {
        problem.value = message(error);
        // The change was perhaps made far down in the list
        await nextTick();
        document.getElementById('report-problem')?.scrollIntoView({ block: 'center' });
    }
}
const unlock = (type: string) => change(() => post('/report/unlock', { type, reason: reasons[type] }));
const assign = (recording: number, part: number, event: Event) => change(() => post('/report/battery', { recording, part, battery: Number((event.target as HTMLSelectElement).value) }));

function rename(row: Report['batteries'][number]) {
    const label = names[row.id]?.trim();
    if (label) void change(() => put(`/batteries/${row.id}`, { label }));
}
async function saveBattery(retired?: { type: string; label: string; retired: boolean }) {
    const data = retired ?? { type: battery.type, label: battery.label, cycles: battery.cycles === '' ? null : battery.cycles };
    try {
        await post('/batteries', data);
        batteryStatus.value = `${data.type} ${data.label} gespeichert.`;
        if (!retired) Object.assign(battery, { label: '', cycles: '' });
        await load();
    } catch (error) {
        batteryStatus.value = `Nicht gespeichert: ${message(error)}`;
    }
}

const MARKS = { none: '', good: 'state-ok', warning: 'state-air', stop: 'state-stop' };
const usage = (factor: number | null) => {
    if (factor === null) return 'zu kurz';
    const more = Math.round(100 * (factor - 1));
    return Math.abs(more) <= 25 ? 'üblich' : more > 0 ? `${more} % mehr als üblich` : `${-more} % weniger als üblich`;
};
const more = (value: number | null, uncertain: number | null) => (value === null ? 'noch nicht messbar' : `${value >= 0 ? '+' : '−'}${number(Math.abs(value))} % (± ${number(uncertain)})`);
const wind = (way: Report['waysHome'][number]) => (!way.way.windKnown ? 'unbekannt' : `${number(way.way.headwind)} m/s${way.windSource === 'live' ? '' : ' (nachträglich)'}`);
</script>

<template>
    <main class="page report">
        <h1>Auswertung</h1>
        <p v-if="problem" id="report-problem" class="note note-stop" role="alert">{{ problem }}</p>
        <p v-if="!report || report.progress" class="hint" role="status">{{ report?.progress ?? 'Wird geladen…' }}</p>
        <template v-if="report">
            <form v-for="lock in report.locks" :key="lock.type" class="note note-stop stack" @submit.prevent="unlock(lock.type)">
                <p>{{ lock.type }} ist gesperrt: Ein Heimflug am {{ day(lock.time) }} hat {{ number(lock.excess) }} Punkte mehr verbraucht als vorsichtig gerechnet. Die Live-Anzeige zeigt für diesen Typ nur noch Alarme.</p>
                <input v-model="reasons[lock.type]" type="text" required minlength="10" aria-label="Ursache" placeholder="Ursache, zum Beispiel: Zuladung war nicht eingetragen">
                <div><button type="submit" class="btn">Sperre aufheben</button></div>
            </form>

            <section class="card pad stack" aria-labelledby="proof-title">
                <h2 id="proof-title">Rückflug-Check</h2>
                <p class="sub">Heimflüge ab 500 m: wirklicher Verbrauch gegen die vorsichtige Rechnung. „Zu spät“ heißt, die Drohne brauchte mehr als vorsichtig gerechnet. Als Nachweis zählen nur Flüge, bei denen dieses Programm lief.</p>
                <div class="table-wrap">
                    <table>
                        <thead><tr><th>Typ</th><th>Heimwege</th><th>Flüge gegen mind. 4 m/s Wind</th><th>davon schnell</th><th>zu spät</th><th>Erprobung</th></tr></thead>
                        <tbody>
                            <tr v-for="row in report.proof" :key="row.type">
                                <td>{{ row.type }}</td><td>{{ row.waysHome }}</td><td>{{ row.against }} von {{ row.neededAgainst }}</td><td>{{ row.fast }} von {{ row.neededFast }}</td><td>{{ row.late }}</td><td>{{ row.verdict }}</td>
                            </tr>
                            <tr v-if="!report.proof.length"><td colspan="6">Noch keine Flüge.</td></tr>
                        </tbody>
                    </table>
                </div>
                <details v-if="report.waysHome.length">
                    <summary>Alle {{ report.waysHome.length }} Heimwege</summary>
                    <div class="table-wrap">
                        <table>
                            <thead><tr><th>Datum</th><th>Typ</th><th>Strecke</th><th>Gegenwind</th><th>Verbraucht</th><th>Erwartet</th><th>Vorsichtig</th><th>laut Drohne</th></tr></thead>
                            <tbody>
                                <tr v-for="(item, i) in report.waysHome" :key="i">
                                    <td>{{ day(item.way.time) }}</td><td>{{ item.type }}</td><td>{{ distance(item.way.distance) }}</td>
                                    <template v-if="item.way.unjudged"><td>–</td><td>nicht heimgekehrt</td><td>nicht auswertbar, bitte prüfen</td><td>–</td><td>–</td></template>
                                    <template v-else>
                                        <td>{{ wind(item) }}</td><td>{{ number(item.way.used) }} Punkte{{ item.way.arrived ? '' : ', nicht heimgekehrt' }}</td><td>{{ number(item.way.expected) }}</td>
                                        <td>{{ item.way.cautious === null ? 'kein sicherer Rückweg' : number(item.way.cautious) }}</td><td>{{ number(item.way.drone) }}</td>
                                    </template>
                                </tr>
                            </tbody>
                        </table>
                    </div>
                </details>
            </section>

            <section class="card pad stack" aria-labelledby="battery-title">
                <h2 id="battery-title">Akkus</h2>
                <p class="sub">Ein Paar der M30T oder M300 zählt als ein Akku. Akkus werden an der Seriennummer erkannt, die Zyklen kommen aus UAV-BOS. Trage nur einmal ein, welche Nummer darauf steht.</p>
                <div class="table-wrap">
                    <table>
                        <thead><tr><th>Akku</th><th>Stand</th><th>Flüge</th><th>Verbrauch gegen die anderen</th><th>Zyklen</th><th></th></tr></thead>
                        <tbody>
                            <tr v-for="row in report.batteries" :key="row.id">
                                <td>
                                    <form v-if="!row.isNamed" class="name-form" @submit.prevent="rename(row)">
                                        <label :for="`name-${row.id}`">{{ row.type }} {{ row.label }}</label>
                                        <span class="with-button"><input :id="`name-${row.id}`" v-model="names[row.id]" type="text" maxlength="30" placeholder="Nummer" autocomplete="off" required><button type="submit" class="btn btn-small">OK</button></span>
                                    </form>
                                    <template v-else>{{ row.type }} {{ row.label }}</template>
                                </td><td><span :class="`state ${MARKS[row.mark]}`">{{ row.state }}</span></td><td>{{ row.flights }}</td><td>{{ more(row.more, row.uncertain) }}</td>
                                <td>{{ row.cycles === null ? 'nicht eingetragen' : `${row.cycles} von ${row.cycleLimit}` }}</td>
                                <td><button type="button" class="link" @click="saveBattery({ type: row.type, label: row.label, retired: !row.retired })">{{ row.retired ? 'wieder nutzen' : 'ausmustern' }}</button></td>
                            </tr>
                            <tr v-if="!report.batteries.length"><td colspan="6">Noch keine Akkus eingetragen.</td></tr>
                        </tbody>
                    </table>
                </div>
                <details>
                <summary>Akku ohne Seriennummer eintragen</summary>
                <form class="report-form" @submit.prevent="saveBattery()">
                    <div class="field"><label for="battery-type">Typ</label><select id="battery-type" v-model="battery.type"><option>M30T</option><option>M4T</option><option>M300</option></select></div>
                    <div class="field"><label for="battery-label">Nummer oder Name</label><input id="battery-label" v-model="battery.label" type="text" maxlength="30" required></div>
                    <div class="field"><label for="battery-cycles">Zyklen (optional)</label><input id="battery-cycles" v-model.number="battery.cycles" type="number" min="0" max="2000" inputmode="numeric"></div>
                    <button type="submit" class="btn">Akku speichern</button>
                </form>
                </details>
                <p v-if="batteryStatus" class="hint" role="status">{{ batteryStatus }}</p>
            </section>

            <section class="card pad stack" aria-labelledby="flights-title">
                <h2 id="flights-title">Flüge</h2>
                <p class="sub">Bei Akkus mit Seriennummer steht der Akku schon fest. Bei den anderen wählst du ihn hier.</p>
                <div class="table-wrap">
                    <table>
                        <thead><tr><th>Start</th><th>Drohne</th><th>Dauer</th><th>Akku von/bis</th><th>Weiteste</th><th>Verbrauch</th><th>Eingesetzter Akku</th></tr></thead>
                        <tbody>
                            <tr v-for="row in report.flights" :key="`${row.recording}.${row.part}`">
                                <td>{{ day(row.time) }}, {{ clock(row.time) }}</td><td>{{ row.drone }}</td><td>{{ number(row.minutes) }} min</td><td>{{ row.from }} → {{ row.to }} %</td>
                                <td><RouterLink v-if="row.farthest >= 300" :to="{ path: '/nachspielen', query: { flug: `flight-${row.recording}-${row.part}` } }">{{ distance(row.farthest) }}</RouterLink><template v-else>{{ distance(row.farthest) }}</template></td>
                                <td>{{ usage(row.factor) }}<template v-if="(row.factor ?? 0) > 1.25">. Zuladung, Regen und Akku prüfen</template></td>
                                <td v-if="row.isFound">{{ report.batteries.find(item => item.id === row.battery)?.label }}</td>
                                <td v-else>
                                    <select :value="row.battery ?? 0" :aria-label="`Akku beim Flug am ${day(row.time)}, ${clock(row.time)}`" @change="assign(row.recording, row.part, $event)">
                                        <option :value="0">unbekannt</option>
                                        <option v-for="item in report.batteries.filter(item => item.type === row.type)" :key="item.id" :value="item.id">{{ item.label }}</option>
                                    </select>
                                </td>
                            </tr>
                            <tr v-if="!report.flights.length"><td colspan="7">Noch keine Flüge. Sie kommen aus dem Flugbuch von UAV-BOS.</td></tr>
                        </tbody>
                    </table>
                </div>
            </section>
        </template>
    </main>
</template>
