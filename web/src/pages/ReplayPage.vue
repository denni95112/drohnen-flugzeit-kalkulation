<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { get, type Point, type Replay, type ReplayChoice } from '../api';
import FlightMap from '../components/FlightMap.vue';
import ReplayChart from '../components/ReplayChart.vue';
import StatusPanel from '../components/StatusPanel.vue';
import { distance, duration, message, percent } from '../text';

const STEP = 10; // seconds between two steps
const route = useRoute();
const router = useRouter();
const choices = ref<ReplayChoice[]>([]);
const chosen = ref('');
const forecast = ref('known');
const floor = ref<number | ''>(''); // empty: as set for the unit
const light = ref<boolean | ''>('');
const replay = ref<Replay | null>(null);
const index = ref(0);
const speed = ref(30);
const timer = ref(0);
const problem = ref('');

const type = computed(() => choices.value.find(choice => choice.id === chosen.value)?.type);
const step = computed(() => replay.value?.steps[index.value] ?? null);
const content = computed(() => {
    if (!step.value || !replay.value) return null;
    const time = step.value.time;
    return {
        home: [0, 0] as Point, position: step.value.position, ahead: step.value.ahead, line: step.value.line ?? [], old: false, alarm: ['red', 'noReturn', 'failure'].includes(step.value.state),
        trail: replay.value.trail.filter(([t]) => t <= time).map(([, x, y]): Point => [x, y])
    };
});
/** Rows where the display changed */
const events = computed(() => {
    let last = '';
    return (replay.value?.steps ?? []).flatMap((item, i) => {
        const state = item.state === 'home' ? `home ${item.level}` : item.state;
        if (state === last) return [];
        last = state;
        return [{ i, item, name: item.state === 'ok' ? 'Weiterflug' : item.state === 'yellow' ? 'Bald umkehren' : item.title }];
    });
});

let running = 0;
async function load(keep: boolean) {
    stop();
    const request = ++running;
    try {
        const query = new URLSearchParams({ forecast: forecast.value, ...(floor.value === '' ? {} : { floor: String(floor.value) }), ...(type.value === 'M300' && light.value !== '' ? { light: String(light.value) } : {}) });
        const answer = await get<Replay>(`/replay/${chosen.value}?${query}`);
        if (request !== running) return; // another choice came in between
        const at = keep ? index.value : 0;
        replay.value = answer;
        index.value = Math.min(at, answer.steps.length - 1);
        problem.value = '';
    } catch (error) {
        if (request === running) problem.value = message(error);
    }
}
onMounted(async () => {
    try {
        choices.value = await get<ReplayChoice[]>('/replay');
        const wanted = route.query.flug;
        chosen.value = choices.value.find(choice => choice.id === wanted)?.id ?? choices.value[0]?.id ?? '';
    } catch (error) {
        problem.value = message(error);
    }
});
watch(chosen, id => {
    if (!id) return;
    void router.replace({ query: { flug: id } });
    void load(false);
});
watch([forecast, floor, light], () => load(true));

function stop() {
    clearInterval(timer.value);
    timer.value = 0;
}
function play() {
    if (timer.value) return stop();
    const last = (replay.value?.steps.length ?? 0) - 1;
    if (index.value >= last) index.value = 0;
    timer.value = window.setInterval(() => {
        if (index.value >= (replay.value?.steps.length ?? 0) - 1) stop();
        else index.value++;
    }, STEP * 1000 / speed.value);
}
watch(speed, () => {
    if (!timer.value) return;
    stop();
    play();
});
function show(i: number) {
    stop();
    index.value = i;
}
onBeforeUnmount(stop);
const demo = computed(() => choices.value.filter(choice => choice.id.startsWith('demo-')));
const own = computed(() => choices.value.filter(choice => !choice.id.startsWith('demo-')));
</script>

<template>
    <main class="page replay">
        <div>
            <h1>Flüge nachspielen</h1>
            <p class="sub">So sieht die Live-Anzeige bei diesem Flug aus. Zum Üben und zum Nachprüfen.</p>
        </div>
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
        <section class="card pad replay-choice" aria-label="Auswahl">
            <div class="field wide">
                <label for="flight">Flug</label>
                <select id="flight" v-model="chosen">
                    <optgroup label="Erfundene Flüge"><option v-for="choice in demo" :key="choice.id" :value="choice.id">{{ choice.title }}</option></optgroup>
                    <optgroup v-if="own.length" label="Eigene Flüge"><option v-for="choice in own" :key="choice.id" :value="choice.id">{{ choice.title }}</option></optgroup>
                </select>
            </div>
            <div class="field">
                <label for="forecast">Vorhersage</label>
                <select id="forecast" v-model="forecast">
                    <option value="known">wie gespeichert</option><option value="calm">sagt Windstille</option><option value="turned">um 180° verdreht</option><option value="none">fehlt</option>
                </select>
            </div>
            <div class="field">
                <label for="floor">Mindestakku</label>
                <select id="floor" v-model="floor"><option value="">wie eingestellt</option><option v-for="value in [20, 25, 30, 35, 40, 50]" :key="value" :value="value">{{ value }} %</option></select>
            </div>
            <div v-if="type === 'M300'" class="field">
                <label for="payload">Zuladung</label>
                <select id="payload" v-model="light"><option value="">wie eingestellt</option><option :value="true">bis 700 g</option><option :value="false">schwer oder unbekannt</option></select>
            </div>
            <p v-if="replay?.note" class="hint">{{ replay.note }}</p>
        </section>

        <template v-if="replay && step">
            <div class="replay-stage">
                <StatusPanel :words="step" :state="step.state" />
                <FlightMap plain :content="content" :place="chosen" />
            </div>
            <section class="card pad stack" aria-label="Zeitverlauf">
                <div class="replay-controls">
                    <button type="button" class="btn btn-primary" @click="play">{{ timer ? 'Anhalten' : 'Abspielen' }}</button>
                    <select v-model="speed" aria-label="Geschwindigkeit"><option :value="10">10-fach</option><option :value="30">30-fach</option><option :value="60">60-fach</option></select>
                    <p class="num replay-clock">{{ duration(step.time) }}</p>
                    <ul class="legend" aria-label="Legende"><li><i class="key-battery"></i>Akku</li><li><i class="key-home"></i>Zuhause noch</li><li><i class="key-floor"></i>Mindestakku</li></ul>
                </div>
                <ReplayChart :steps="replay.steps" :index="index" @choose="show" />
                <input type="range" min="0" :max="replay.steps.length - 1" step="1" :value="index" aria-label="Zeitpunkt im Flug" :aria-valuetext="`${duration(step.time)} nach dem Start`" @input="show(Number(($event.target as HTMLInputElement).value))">
                <h2>Ablauf</h2>
                <div class="table-wrap">
                    <table class="events">
                        <thead><tr><th>Zeit</th><th>Anzeige</th><th>Akku</th><th>Zuhause noch</th><th>Entfernung</th></tr></thead>
                        <tbody>
                            <tr v-for="event in events" :key="event.i">
                                <td><button type="button" class="link" @click="show(event.i)">{{ duration(event.item.time) }}</button></td><td>{{ event.name }}</td>
                                <td>{{ percent(event.item.percent) }}</td><td>{{ percent(event.item.arrival) }}</td><td>{{ distance(event.item.distance) }}</td>
                            </tr>
                        </tbody>
                    </table>
                </div>
            </section>
        </template>
    </main>
</template>
