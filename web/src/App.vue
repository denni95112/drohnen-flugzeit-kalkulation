<script setup lang="ts">
import { computed, ref, watch, watchEffect } from 'vue';
import { useRoute } from 'vue-router';
import AppNav from './components/AppNav.vue';
import { alarmText, alarms, drones, latest, rank, silence, startLive } from './live';
import { session } from './session';
import { notice } from './router';
import { beep, sound, SOUND_TEXT, toggleSound } from './sound';

const route = useRoute();
const failed = ref(false);
window.addEventListener('display-failed', () => {
    if (failed.value) return;
    failed.value = true;
    void beep(3);
});
watch(() => session.loggedIn, loggedIn => { if (loggedIn) startLive(); }, { immediate: true });
const reload = () => window.location.reload();

// The title is all that can be seen while another window is in front
const isLive = computed(() => route.path === '/');
watchEffect(() => {
    const worst = drones.value.reduce<typeof drones.value[0] | null>((a, b) => (!a || rank(b) > rank(a) ? b : a), null);
    document.title = failed.value ? 'Anzeige ausgefallen'
        : worst && (isLive.value || worst.level === 'alarm') ? `${worst.title} – ${worst.name}` : `${route.meta.title ?? 'Live'} – Flugzeit-Kalkulation`;
});

// On every page: a sound every 30 seconds while there is an alarm
let warnedAt = 0;
watch([latest, silence, sound], () => {
    if (!alarms.value.length) warnedAt = 0;
    else if (sound.value !== 'off' && Math.abs(Date.now() - warnedAt) >= 30000) {
        warnedAt = Date.now();
        void beep(3);
    }
});
</script>

<template>
    <main v-if="failed" class="page">
        <div class="range-panel range-alarm" role="alert">
            <div>
                <p class="range-title">Anzeige ausgefallen</p>
                <p class="range-value">Bis zum Neuladen gelten Controller und Umkehrkarte.</p>
            </div>
            <button type="button" class="btn" @click="reload">Seite neu laden</button>
        </div>
    </main>
    <template v-else>
        <AppNav v-if="session.loggedIn" />
        <p v-if="session.demo" class="demo-note"><strong>Vorführung</strong> mit erfundenen Flügen</p>
        <div v-if="!isLive && alarms.length" class="alarm-bar" role="alert">
            <RouterLink v-for="drone in alarms" :key="drone.id" :to="{ path: '/', query: { drohne: drone.id } }" class="btn range-alarm">{{ drone.name }}: {{ alarmText(drone) }}</RouterLink>
        </div>
        <div v-if="notice || (!isLive && sound === 'paused')" class="page-notes">
            <p v-if="notice" class="note note-stop" role="alert">{{ notice }}</p>
            <button v-if="!isLive && sound === 'paused'" type="button" class="btn btn-air" @click="toggleSound">{{ SOUND_TEXT.paused }}</button>
        </div>
        <RouterView />
    </template>
</template>
