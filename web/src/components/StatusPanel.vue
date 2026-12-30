<script setup lang="ts">
import { ref, watch } from 'vue';
import type { Statement } from '../api';

// The state in words
const props = defineProps<{ words: Statement; name?: string; state?: string }>();

// Screen readers hear a new state at once, not every changed number
const spoken = ref('');
watch(() => [props.name, props.words.level, props.state], () => {
    spoken.value = [props.name, props.words.title.replace(/ seit \d+ s$/, ''), props.words.level === 'alarm' ? props.words.value : ''].filter(Boolean).join(': ');
}, { immediate: true });
</script>

<template>
    <section :class="`range-panel range-${words.level}`" :aria-label="name || 'Anzeige'">
        <p class="visually-hidden" :role="words.level === 'alarm' ? 'alert' : 'status'">{{ spoken }}</p>
        <div class="range-words">
            <p v-if="name" class="range-name">{{ name }}</p>
            <p class="range-title">{{ words.title }}</p>
            <p v-if="words.value" class="range-value">{{ words.value }}</p>
        </div>
        <ul v-if="words.details.length">
            <li v-for="line in words.details" :key="line">{{ line }}</li>
        </ul>
        <slot />
    </section>
</template>
