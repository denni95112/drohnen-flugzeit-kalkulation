<script setup lang="ts">
import L from 'leaflet';
import { onBeforeUnmount, onMounted, useTemplateRef, watch } from 'vue';
import type { Point } from '../api';

export interface MapContent { home: Point | null; position: Point | null; ahead: Point | null; line: Point[]; trail: Point[]; alarm: boolean; old: boolean }

/*
 * One careful line. Outside is tinted, inside stays as it is: green would look like a permission.
 * plain: made-up and kept flights have no place. Points are metres then, and rings show the scale.
 */
const props = defineProps<{ content: MapContent | null; plain?: boolean; others?: { id: string; name: string; position: Point; alarm: boolean }[]; place?: string }>();
const emit = defineEmits<{ choose: [id: string] }>();

const box = useTemplateRef<HTMLElement>('box');
const DEGREES = 180 / Math.PI / 6371000;
const toLatLng = ([a, b]: Point): L.LatLngTuple => (props.plain ? [b * DEGREES, a * DEGREES] : [a, b]);
const point = (className: string) => L.divIcon({ className: '', html: `<div class="${className}"></div>`, iconSize: [0, 0] });

let map: L.Map | null = null;
let follow = true; // until somebody moves or zooms the map
let isFitting = false;
let observer: ResizeObserver | null = null;
const style = { interactive: false, smoothFactor: 0.5 };
const outside = L.polygon([], { className: 'range-outside', stroke: false, fillRule: 'evenodd', ...style });
const edge = L.polygon([], { className: 'range-edge', weight: 9, fill: false, ...style });
const line = L.polygon([], { className: 'range-line', weight: 4, fill: false, ...style });
const wayHome = L.polyline([], { className: 'range-home', ...style });
const ahead = L.polyline([], { className: 'range-ahead', weight: 4, ...style });
const trail = L.polyline([], { className: 'range-trail', ...style });
const rings = L.layerGroup();
const others = L.layerGroup();
const start = L.marker([0, 0], { icon: point('map-start'), alt: 'Startpunkt', interactive: false });
const drone = L.marker([0, 0], { icon: point('map-drone'), alt: 'Drohne', zIndexOffset: 500, interactive: false });

function put(marker: L.Marker, position: Point | null) {
    if (position && map) marker.setLatLng(toLatLng(position)).addTo(map);
    else marker.remove();
}

function draw() {
    if (!map) return;
    const content = props.content;
    const shown = content?.line.map(toLatLng) ?? [];
    // Far outside, so that no edge of the tint is visible
    const centre = content?.home && toLatLng(content.home);
    outside.setLatLngs(shown.length && centre ? [[[-1, -2], [1, -2], [1, 2], [-1, 2]].map(([a, b]): L.LatLngTuple => [centre[0] + a!, centre[1] + b!]), shown] : []);
    edge.setLatLngs(shown);
    line.setLatLngs(shown);
    wayHome.setLatLngs(content?.alarm && content.home && content.position ? [toLatLng(content.position), toLatLng(content.home)] : []);
    ahead.setLatLngs(content?.ahead && content.position ? [toLatLng(content.position), toLatLng(content.ahead)] : []);
    trail.setLatLngs(content?.trail.map(toLatLng) ?? []);
    put(start, content?.home ?? null);
    drone.setIcon(point(`map-drone${content?.old ? ' old' : ''}`));
    put(drone, content?.position ?? null);
    others.clearLayers();
    for (const other of props.others ?? []) {
        L.marker(toLatLng(other.position), { icon: point(`map-drone other${other.alarm ? ' alarm' : ''}`), title: other.name, alt: other.name }).bindTooltip(other.name, { permanent: true, direction: 'right', offset: [10, 0], className: 'map-name' })
            .on('click', () => emit('choose', other.id)).addTo(others);
    }
    fit();
}

function fit() {
    if (!map || !follow || !props.content) return;
    const { home, position, line: points, trail: flown } = props.content;
    const visible = [home, position, ...points, ...(props.plain ? flown : [])].filter((item): item is Point => item !== null).map(toLatLng);
    if (!visible.length) return;
    const bounds = L.latLngBounds(visible);
    const view = map.getBounds();
    const tooSmall = Math.abs(view.getNorth() - view.getSouth()) > 4 * Math.max(0.004, bounds.getNorth() - bounds.getSouth());
    // A running animation would swallow the next change
    if (view.contains(bounds) && !tooSmall) return;
    isFitting = true;
    map.fitBounds(bounds, { padding: [30, 30], maxZoom: 16, animate: false });
    isFitting = false;
}

function showAll() {
    follow = true;
    fit();
}
defineExpose({ showAll });

onMounted(() => {
    map = L.map(box.value!, { zoomSnap: props.plain ? 0.25 : 1 }).setView(props.plain ? [0, 0] : [54, 9], props.plain ? 13 : 7);
    map.attributionControl.setPrefix(false);
    L.control.scale({ imperial: false }).addTo(map);
    if (props.plain) {
        for (let km = 1; km <= 8; km++) {
            L.circle([0, 0], { radius: km * 1000, className: 'map-ring', interactive: false }).addTo(rings);
            L.marker(toLatLng([0, km * 1000]), { icon: L.divIcon({ className: 'map-ring-label', html: `${km} km`, iconAnchor: [14, 16] }), interactive: false }).addTo(rings);
        }
        rings.addTo(map);
    } else {
        L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a>' }).addTo(map);
    }
    for (const layer of [outside, edge, line, trail, wayHome, ahead, others]) layer.addTo(map);
    map.on('dragstart', () => { follow = false; });
    map.on('zoomstart', () => { if (!isFitting) follow = false; });
    observer = new ResizeObserver(() => {
        isFitting = true;
        map?.invalidateSize({ animate: false });
        isFitting = false;
        fit();
    });
    observer.observe(box.value!);
    draw();
});
onBeforeUnmount(() => {
    observer?.disconnect();
    map?.remove();
    map = null;
});
watch(() => [props.content, props.others], draw);
// Another drone or flight: show all of it again
watch(() => props.place, showAll);
</script>

<template>
    <div class="map-frame">
        <div ref="box" :class="['map', { plain }]" role="region" aria-label="Karte mit Umkehrgrenze"></div>
        <button type="button" class="btn btn-small map-fit" @click="showAll">Alles zeigen</button>
    </div>
</template>
