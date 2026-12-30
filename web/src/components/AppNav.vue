<script setup lang="ts">
import { onBeforeUnmount, onMounted } from 'vue';
import { session } from '../session';

const pages = [
    { to: '/', name: 'Live', icon: 'M12 3l7.5 5.2-1.6 9.3-8.4 3-5.7-6.8 1.7-7.6z M11 13a1.6 1.6 0 1 0 .01 0' },
    { to: '/auswertung', name: 'Auswertung', icon: 'M4 20V10 M10 20V4 M16 20v-7 M21 20H3' },
    { to: '/nachspielen', name: 'Nachspielen', icon: 'M3.5 12a8.5 8.5 0 1 0 2.6-6.1L3.5 8.4 M3.5 3.5v5h5 M10 8.8l5 3.2-5 3.2z' },
    { to: '/umkehrkarte', name: 'Umkehrkarte', icon: 'M4 5h16v14H4z M4 10h16 M10 10v9 M15 10v9' },
    { to: '/einstellungen', name: 'Einstellungen', icon: 'M4 7h9 M17 7h3 M15 5v4 M4 17h3 M11 17h9 M9 15v4 M4 12h12 M18 12h2 M17 10v4' }
];
onMounted(() => document.body.classList.add('has-nav'));
onBeforeUnmount(() => document.body.classList.remove('has-nav'));
</script>

<template>
    <nav class="app-nav" aria-label="Seiten">
        <RouterLink v-for="page in pages" :key="page.to" :to="page.to" class="nav-item">
            <svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><path :d="page.icon" /></svg>
            <span>{{ page.name }}</span>
            <span v-if="page.to === '/einstellungen' && session.hasUpdate" class="nav-new">Update</span>
        </RouterLink>
    </nav>
</template>
