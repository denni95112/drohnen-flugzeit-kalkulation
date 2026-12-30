import { computed, ref } from 'vue';

// Off until somebody switches it on: browsers only allow sound after a click
const REMEMBER = 'sound-wanted';
const isWanted = ref(false);
try {
    // The page had to be loaded again by itself: the sound is not forgotten, but needs another tap
    isWanted.value = sessionStorage.getItem(REMEMBER) === '1';
    sessionStorage.removeItem(REMEMBER);
} catch { /* then it is off */ }
export function rememberSound() {
    try { if (isWanted.value) sessionStorage.setItem(REMEMBER, '1'); } catch { /* then it is off */ }
}
const isRunning = ref(false);
let audio: AudioContext | null = null;

/** paused: the device has stopped the sound, for example after locking the screen. Then it needs another tap */
export const SOUND_TEXT = { off: 'Ton einschalten', on: 'Ton ausschalten', paused: 'Ton angehalten, bitte antippen' };
export const sound = computed(() => (!isWanted.value ? 'off' : isRunning.value ? 'on' : 'paused'));

async function resume(): Promise<boolean> {
    if (!audio) return false;
    if (audio.state !== 'running') {
        // Some browsers never answer without a tap
        await Promise.race([audio.resume().catch(() => {}), new Promise(done => setTimeout(done, 500))]);
    }
    isRunning.value = audio.state === 'running';
    return isRunning.value;
}

export async function beep(times: number) {
    if (!audio || !await resume()) return;
    for (let i = 0; i < times; i++) {
        const tone = audio.createOscillator();
        const volume = audio.createGain();
        const from = audio.currentTime + i * 0.45;
        tone.frequency.value = i % 2 ? 700 : 950;
        volume.gain.setValueAtTime(0.0001, from);
        volume.gain.exponentialRampToValueAtTime(0.6, from + 0.02);
        volume.gain.setValueAtTime(0.6, from + 0.3);
        volume.gain.exponentialRampToValueAtTime(0.0001, from + 0.36);
        tone.connect(volume).connect(audio.destination);
        tone.start(from);
        tone.stop(from + 0.4);
    }
}

export async function toggleSound() {
    if (audio && isRunning.value) {
        void audio.close();
        audio = null;
        isWanted.value = isRunning.value = false;
        return;
    }
    if (!audio) {
        audio = new AudioContext();
        audio.addEventListener('statechange', () => { isRunning.value = audio?.state === 'running'; });
    }
    isWanted.value = true;
    await beep(1);
}
document.addEventListener('visibilitychange', () => { if (!document.hidden) void resume(); });
