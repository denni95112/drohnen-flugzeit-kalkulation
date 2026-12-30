<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, useTemplateRef } from 'vue';
import type { ReplayStep } from '../api';
import { percent } from '../text';

// Battery and "home with" over the flight, also used to choose the moment
const props = defineProps<{ steps: ReplayStep[]; index: number }>();
const emit = defineEmits<{ choose: [index: number] }>();

const LEFT = 38, RIGHT = 14, TOP = 12, BOTTOM = 44, HEIGHT = 230;
const box = useTemplateRef<HTMLElement>('box');
const width = ref(600);
let observer: ResizeObserver | null = null;
onMounted(() => {
    observer = new ResizeObserver(() => { width.value = Math.max(280, box.value?.clientWidth ?? 600); });
    observer.observe(box.value!);
});
onBeforeUnmount(() => observer?.disconnect());

const end = computed(() => props.steps[props.steps.length - 1]?.time || 1);
const x = (time: number) => LEFT + (width.value - LEFT - RIGHT) * time / end.value;
const y = (value: number) => TOP + (HEIGHT - TOP - BOTTOM) * (1 - Math.min(100, Math.max(0, value)) / 100);

const minutes = computed(() => {
    const total = end.value / 60;
    const every = [1, 2, 5, 10].find(step => total / step <= Math.max(3, width.value / 90)) ?? 20;
    return Array.from({ length: Math.floor(total / every) + 1 }, (_, i) => i * every);
});
/** State below the lines */
const bands = computed(() => {
    const list: { level: string; from: number; to: number }[] = [];
    props.steps.forEach((step, i) => {
        const last = list[list.length - 1];
        const next = x((props.steps[i + 1] ?? step).time);
        if (last?.level === step.level) last.to = next;
        else list.push({ level: step.level, from: x(step.time), to: next });
    });
    return list;
});
function path(value: (step: ReplayStep) => number | null) {
    let d = '';
    let open = false;
    for (const step of props.steps) {
        const v = value(step);
        if (v !== null) d += `${open ? 'L' : 'M'}${x(step.time).toFixed(1)} ${y(v).toFixed(1)}`;
        open = v !== null;
    }
    return d;
}
const floor = computed(() => props.steps.find(step => step.floor > 0)?.floor ?? 25);
const now = computed(() => props.steps[props.index]);

/** The two labels must not lie on each other */
const labels = computed(() => {
    const step = now.value;
    if (!step) return [];
    const left = x(step.time) > width.value - 80;
    const items = [{ value: step.percent, other: step.arrival, name: 'battery' }, { value: step.arrival, other: step.percent, name: 'home' }];
    return items.filter((item): item is { value: number; other: number | null; name: string } => item.value !== null).map(item => {
        const close = item.other !== null && Math.abs(y(item.other) - y(item.value)) < 16;
        return { name: item.name, cy: y(item.value), x: x(step.time) + (left ? -10 : 10), y: y(item.value) + (close ? (item.value >= item.other! ? -8 : 18) : 5), anchor: left ? 'end' as const : 'start' as const, text: percent(item.value) };
    });
});

function choose(event: PointerEvent) {
    const share = (event.clientX - box.value!.getBoundingClientRect().left - LEFT) / (width.value - LEFT - RIGHT);
    emit('choose', Math.round(Math.min(1, Math.max(0, share)) * (props.steps.length - 1)));
}
function down(event: PointerEvent) {
    box.value!.setPointerCapture(event.pointerId);
    choose(event);
}
const move = (event: PointerEvent) => { if (event.buttons) choose(event); };
</script>

<template>
    <div ref="box" class="chart" @pointerdown="down" @pointermove="move">
        <svg :viewBox="`0 0 ${width} ${HEIGHT}`" role="img" aria-label="Akku und Akku bei der Landung über der Flugzeit">
            <template v-for="value in [0, 25, 50, 75, 100]" :key="value">
                <line class="grid" :x1="LEFT" :x2="width - RIGHT" :y1="y(value)" :y2="y(value)" />
                <text :x="LEFT - 7" :y="y(value) + 4" text-anchor="end">{{ value === 100 ? '100 %' : value }}</text>
            </template>
            <text v-for="minute in minutes" :key="minute" :x="x(minute * 60)" :y="HEIGHT - 4" :text-anchor="minute ? 'middle' : 'start'">{{ minute ? `${minute} min` : 'Start' }}</text>
            <rect v-for="(band, i) in bands" :key="`band-${i}`" :class="`band-${band.level}`" :x="band.from" :y="HEIGHT - BOTTOM + 10" :width="Math.max(1, band.to - band.from - 1)" height="10" rx="2" />
            <line class="floor" :x1="LEFT" :x2="width - RIGHT" :y1="y(floor)" :y2="y(floor)" />
            <path class="battery" :d="path(step => step.percent)" />
            <path class="home" :d="path(step => step.arrival)" />
            <g v-if="now">
                <line class="cursor" :x1="x(now.time)" :x2="x(now.time)" :y1="TOP" :y2="HEIGHT - BOTTOM + 22" />
                <template v-for="label in labels" :key="label.name">
                    <circle :class="`dot dot-${label.name}`" r="5" :cx="x(now.time)" :cy="label.cy" />
                    <text class="name" :x="label.x" :y="label.y" :text-anchor="label.anchor">{{ label.text }}</text>
                </template>
            </g>
        </svg>
    </div>
</template>
