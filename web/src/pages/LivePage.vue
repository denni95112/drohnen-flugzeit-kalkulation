<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import type { DroneView, Level } from '../api';
import DroneForms from '../components/DroneForms.vue';
import FlightMap from '../components/FlightMap.vue';
import StatusPanel from '../components/StatusPanel.vue';
import { alarmText, alarms, drones, isSilent, latest, maps, rank, silence } from '../live';
import { sound, SOUND_TEXT, toggleSound } from '../sound';
import { clock, number } from '../text';

const route = useRoute();
const chosen = ref<string | null>(typeof route.query.drohne === 'string' ? route.query.drohne : null); // by a person
const shownId = ref<string | null>(null);
const formsOpen = ref(false);

// Without a choice the page only changes to a drone that is worse off, never back to a calmer one
watch(drones, list => {
    if (latest.value && !list.some(drone => drone.id === chosen.value)) chosen.value = null;
    const worst = list.reduce<DroneView | null>((a, b) => (!a || rank(b) > rank(a) ? b : a), null);
    const current = list.find(drone => drone.id === shownId.value);
    shownId.value = chosen.value ?? (current && worst && rank(current) >= rank(worst) ? current.id : worst?.id ?? null);
}, { immediate: true });
watch(() => route.query.drohne, id => { if (typeof id === 'string') choose(id); });

const shown = computed(() => drones.value.find(drone => drone.id === shownId.value) ?? null);
const otherAlarms = computed(() => alarms.value.filter(drone => drone.id !== shownId.value));
const map = computed(() => (shown.value && maps.get(shown.value.id)) || null);
/** Is this drone in the last message? Otherwise the line gets too large by the minute */
const isCurrent = computed(() => !isSilent.value && Boolean(latest.value?.drones.some(drone => drone.id === shownId.value)));
const content = computed(() => (map.value && !isCurrent.value ? { ...map.value, line: [], ahead: null, old: true, alarm: map.value.alarm } : map.value));
const others = computed(() => drones.value.filter(drone => drone.id !== shownId.value && drone.position).map(drone => ({ id: drone.id, name: drone.name, position: drone.position!, alarm: drone.level === 'alarm' })));
const idle = computed(() => {
    if (!latest.value) return { level: 'grey' as Level, title: 'Wird geladen…', value: '', details: [] };
    return isSilent.value ? { level: 'grey' as Level, title: 'Keine Aussage möglich', value: '', details: [`Keine Verbindung zum Server seit ${Math.round(silence.value!)} s.`] } : latest.value.idle;
});
const heart = computed(() => {
    const parts = [];
    if (shown.value && isCurrent.value) parts.push(`Daten ${number(shown.value.age)} s alt`);
    if (shown.value?.battery) parts.push(shown.value.newBattery === null ? `Akku ${shown.value.battery}` : 'neuer Akku ohne Nummer');
    if (shown.value?.forecastRun) parts.push(`Windvorhersage von ${clock(shown.value.forecastRun)} Uhr`);
    if (isSilent.value) parts.push(`Server zuletzt vor ${Math.round(silence.value!)} s`);
    return parts.join(' · ');
});

// The screen stays on while the page is visible. Browsers only allow it with HTTPS or on the server itself
async function keepAwake() {
    if (document.hidden) return;
    try { await navigator.wakeLock?.request('screen'); } catch { /* for example with a low battery */ }
}
onMounted(() => {
    void keepAwake();
    document.addEventListener('visibilitychange', keepAwake);
});
onBeforeUnmount(() => document.removeEventListener('visibilitychange', keepAwake));

/** A new object with every tap, also on the same drone again */
const tapped = ref<{ id: string } | null>(null);
function choose(id: string) {
    chosen.value = shownId.value = id;
    tapped.value = { id };
}
</script>

<template>
    <main class="live-page">
        <h1 class="visually-hidden">Live-Anzeige</h1>
        <p class="range-trial"><strong>Erprobung.</strong> Nur zum Mitlesen. Es gelten die Warnungen von DJI und die Entscheidung des Piloten. Kein Rot ist keine Freigabe.</p>
        <p v-if="latest?.problem && !isSilent" class="note note-stop" role="alert">{{ latest.problem }} <RouterLink v-if="latest.problem.includes('Einstellungen')" to="/einstellungen">Einstellungen öffnen</RouterLink></p>
        <template v-if="!isSilent">
            <p v-for="note in latest?.notes" :key="note" class="note note-air" role="status">{{ note }}</p>
        </template>
        <div v-if="otherAlarms.length" class="live-others" role="alert">
            <button v-for="drone in otherAlarms" :key="drone.id" type="button" class="btn range-alarm" @click="choose(drone.id)">{{ drone.name }}: {{ alarmText(drone) }}</button>
        </div>
        <div v-if="drones.length > 1" class="live-tabs" role="group" aria-label="Drohne auswählen">
            <button v-for="drone in drones" :key="drone.id" type="button" :class="`btn range-${drone.level}`" :aria-pressed="drone.id === shownId" @click="choose(drone.id)">
                <strong>{{ drone.name }}</strong><small>{{ drone.title }}</small>
            </button>
        </div>
        <div class="live-stage">
            <div class="live-side">
                <StatusPanel v-if="shown" :words="shown" :name="shown.name" :state="shown.state" />
                <StatusPanel v-else :words="idle" />
                <div class="live-heart">
                    <span>{{ heart }}</span>
                    <button type="button" :class="['btn btn-small', { 'btn-air': sound === 'paused' }]" :aria-pressed="sound === 'on'" @click="toggleSound">{{ SOUND_TEXT[sound] }}</button>
                </div>
                <details class="card change" @toggle="formsOpen = ($event.target as HTMLDetailsElement).open">
                    <summary>Akku, Wind und Grenze eintragen</summary>
                    <DroneForms v-if="formsOpen" :drone="shownId" :tapped="tapped" />
                </details>
            </div>
            <FlightMap :content="content" :others="others" :place="shownId ?? ''" @choose="choose" />
        </div>
    </main>
</template>
