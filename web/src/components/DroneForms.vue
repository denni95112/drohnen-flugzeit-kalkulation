<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { get, post, put, type Entries, type Mission } from '../api';
import { latest } from '../live';
import { message } from '../text';

// Battery, wind and line in UAV-BOS for one drone
// tapped: a person has changed to this drone, so the form follows. Never by itself, while somebody is typing
const props = defineProps<{ drone: string | null; tapped: { id: string } | null }>();

const entries = ref<Entries | null>(null);
const missions = ref<Mission[] | null>(null);
const missionProblem = ref('');
const chosen = ref('');
const wind = ref<number | ''>('');
const battery = ref<number | ''>('');
const status = ref({ text: '', failed: false });

const known = computed(() => entries.value?.drones.find(drone => drone.id === chosen.value) ?? null);
const batteries = computed(() => entries.value?.batteries.filter(item => item.type === known.value?.type) ?? []);
/** In the air the one of this flight, on the ground the one entered for the next take-off */
const inUse = computed(() => {
    const flying = latest.value?.drones.find(drone => drone.id === chosen.value);
    return flying ? batteries.value.find(item => item.label === flying.battery)?.id ?? '' : known.value?.battery ?? '';
});
/** Found by its serial number, then nobody has to choose */
const flying = computed(() => latest.value?.drones.find(drone => drone.id === chosen.value) ?? null);
const found = computed(() => {
    if (flying.value) return flying.value.isFound ? { id: flying.value.newBattery, label: flying.value.battery!, isNew: flying.value.newBattery !== null } : null;
    const item = batteries.value.find(battery => battery.id === known.value?.found);
    return item ? { id: item.id, label: item.label, isNew: item.label.startsWith('…') } : null;
});
const label = ref('');
const zone = computed(() => entries.value?.zones[chosen.value] ?? '');
const zoneState = computed(() => latest.value?.zones[chosen.value] ?? null);

async function load() {
    try {
        entries.value = await get<Entries>('/entries');
        if (!known.value) chosen.value = props.drone ?? entries.value.drones[0]?.id ?? '';
    } catch (error) {
        status.value = { text: message(error), failed: true };
    }
    try {
        missions.value = await get<Mission[]>('/missions');
        missionProblem.value = '';
    } catch (error) {
        missionProblem.value = message(error);
    }
}
onMounted(load);
watch(() => props.tapped, tap => { if (tap && entries.value?.drones.some(drone => drone.id === tap.id)) chosen.value = tap.id; });
watch([chosen, inUse], () => { battery.value = inUse.value; }, { immediate: true });
watch(chosen, () => {
    status.value = { text: '', failed: false };
    wind.value = '';
});

async function save(run: () => Promise<unknown>, text: string) {
    status.value = { text: 'Wird gespeichert…', failed: false };
    try {
        await run();
        status.value = { text, failed: false };
    } catch (error) {
        status.value = { text: `Nicht gespeichert: ${message(error)}`, failed: true };
    }
}
const refresh = async () => { entries.value = await get<Entries>('/entries'); };
const saveWind = () => save(() => post(`/drones/${chosen.value}/wind`, { speed: wind.value }), `${wind.value} m/s eingetragen für ${known.value?.name}.`);
const saveBattery = () => battery.value !== '' && save(async () => {
    await post(`/drones/${chosen.value}/battery`, { battery: battery.value });
    await refresh();
}, `Akku eingetragen für ${known.value?.name}.`);
const nameBattery = () => save(async () => {
    await put(`/batteries/${found.value!.id}`, { label: label.value });
    label.value = '';
    await refresh();
}, 'Gespeichert. Der Akku wird ab jetzt immer erkannt.');
const saveZone = (event: Event) => save(async () => {
    await put(`/drones/${chosen.value}/zone`, { mission: (event.target as HTMLSelectElement).value });
    await refresh();
}, 'Gespeichert.');
</script>

<template>
    <div v-if="entries" class="pad stack">
        <p v-if="!entries.drones.length" class="hint">Noch keine Drohne bekannt.</p>
        <template v-else>
            <div v-if="entries.drones.length > 1" class="field">
                <label for="form-drone">Drohne</label>
                <select id="form-drone" v-model="chosen">
                    <option v-for="drone in entries.drones" :key="drone.id" :value="drone.id">{{ drone.name }}</option>
                </select>
            </div>
            <form v-if="found?.isNew" class="field" @submit.prevent="nameBattery">
                <label for="battery-name">Neuer Akku {{ found.label }}: Welche Nummer steht darauf?</label>
                <div class="with-button">
                    <input id="battery-name" v-model="label" type="text" maxlength="30" autocomplete="off" required>
                    <button type="submit" class="btn">Speichern</button>
                </div>
                <p class="hint">Nur einmal nötig, danach wird er an der Seriennummer erkannt.</p>
            </form>
            <div v-else-if="found" class="field">
                <span class="label">Akku in der Drohne</span>
                <p><strong>{{ found.label }}</strong> <span class="hint">an der Seriennummer erkannt</span></p>
            </div>
            <div v-else class="field">
                <label for="battery">Akku in der Drohne</label>
                <select v-if="batteries.length" id="battery" v-model="battery" @change="saveBattery">
                    <option value="" disabled>nicht eingetragen</option>
                    <option v-for="item in batteries" :key="item.id" :value="item.id">{{ item.label }}</option>
                </select>
                <p v-else class="hint">Trage deine Akkus zuerst unter <RouterLink to="/auswertung">Auswertung</RouterLink> ein.</p>
            </div>
            <form class="field" @submit.prevent="saveWind">
                <label for="wind">Wind laut Controller, m/s</label>
                <div class="with-button">
                    <input id="wind" v-model.number="wind" type="number" min="0" max="40" step="1" inputmode="numeric" required>
                    <button type="submit" class="btn">Eintragen</button>
                </div>
                <p class="hint">Nur die Stärke. Gilt 20 Minuten und kann die Reichweite nur verkürzen.</p>
            </form>
            <div class="field">
                <label for="zone">Umkehrgrenze in UAV-BOS zeichnen</label>
                <select id="zone" :value="zone" @change="saveZone">
                    <option value="">nicht zeichnen</option>
                    <option v-if="zone && !missions?.some(mission => mission.id === zone)" :value="zone">gewählte Mission</option>
                    <option v-for="mission in missions ?? []" :key="mission.id" :value="mission.id">{{ mission.name }}</option>
                </select>
                <p v-if="zoneState" :class="zoneState.failed ? 'note note-stop' : 'hint'">{{ zoneState.text }}</p>
                <p v-else class="hint">{{ missionProblem || 'Alle in der Mission sehen die Fläche. Sie wird laufend erneuert und verschwindet bei Rot.' }}</p>
            </div>
            <p v-if="status.text" :class="status.failed ? 'note note-stop' : 'hint'" role="status">{{ status.text }}</p>
        </template>
    </div>
    <p v-else class="pad hint">{{ status.text || 'Wird geladen…' }}</p>
</template>
