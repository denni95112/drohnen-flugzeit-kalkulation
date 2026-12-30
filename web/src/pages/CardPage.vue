<script lang="ts">
import { get, type Card } from '../api';

// Loaded with the program: this page is needed most when the server is gone
let known: Card | null = null;
void get<Card>('/card').then(card => { known = card; }).catch(() => { /* again when the page is opened */ });
</script>

<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { session } from '../session';
import { message } from '../text';

const card = ref<Card | null>(known);
const problem = ref('');
onMounted(async () => {
    try { card.value = known = await get<Card>('/card'); } catch (error) { if (!known) problem.value = message(error); }
});
const print = () => window.print();
</script>

<template>
    <main class="page card-page">
        <div class="actions no-print">
            <button type="button" class="btn btn-primary" @click="print">Drucken (A5 quer)</button>
            <RouterLink v-if="!session.loggedIn" to="/anmelden" class="btn">Zur Anmeldung</RouterLink>
        </div>
        <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
        <article v-if="card" class="turn-card">
            <h1>Umkehren, sobald der Akku darunter fällt</h1>
            <p class="rule">Merkregel: <strong>{{ card.base }} % + Zuschlag je Kilometer</strong> Entfernung vom Startpunkt</p>
            <table>
                <thead><tr><th>Wind in 100 m Höhe</th><th v-for="km in card.distances" :key="km">{{ km }} km</th></tr></thead>
                <tbody>
                    <tr v-for="(row, i) in card.rows" :key="row.upTo">
                        <th>{{ i ? `über ${card.rows[i - 1]!.upTo} bis ${row.upTo} m/s` : `bis ${row.upTo} m/s` }}<small>{{ row.perKilometre }} je km{{ i === 1 ? ', auch bei unbekanntem Wind' : '' }}</small></th>
                        <td v-for="(value, k) in row.percent" :key="k" :class="{ never: value === null }">{{ value === null ? 'nicht so weit' : `${value} %` }}</td>
                    </tr>
                </tbody>
            </table>
            <ul>
                <li><strong>Wind am Boden zählt nicht.</strong> Ihr kennt den Wind in der Höhe nicht? Dann gilt die mittlere Zeile.</li>
                <li><strong>Über 9 m/s</strong> nicht mit dem Wind hinausfliegen. Besser immer zuerst gegen den Wind.</li>
                <li><strong>Kälte:</strong> M4T unter 10 °C 5 Punkte mehr, unter 0 °C 10 mehr. M30T und M300 unter 5 °C 3 mehr, unter 0 °C 5 mehr.</li>
                <li>M300 mit schwerer Zuladung (über 700 g): immer eine Zeile tiefer ablesen.</li>
            </ul>
            <p class="proviso"><strong>Gerechnet, nicht im Flug geprüft</strong> (Rückrechnung an einem langen Flug mit der M30T). Warnungen von DJI und die Entscheidung des Piloten gehen immer vor.</p>
        </article>
    </main>
</template>
