// Requests to the server and the types of its answers

export type Level = 'grey' | 'normal' | 'warning' | 'alarm';
export type FlightState = 'unknown' | 'failure' | 'red' | 'noReturn' | 'noData' | 'home' | 'near' | 'yellow' | 'ok';
/** Latitude and longitude, or metres to the east and north in a replay */
export type Point = [number, number];

export interface Statement { level: Level; title: string; value: string; details: string[] }
export interface DroneView extends Statement {
    id: string; name: string; type: string | null; state: FlightState; age: number; position: Point | null; distance: number | null; battery: string | null; isFound: boolean; newBattery: number | null; forecastRun: number | null;
}
export interface LiveMessage {
    time: number; drones: DroneView[]; idle: Statement; problem: string | null; notes: string[]; unseen: boolean; looked: string[]; zones: Record<string, { text: string; failed: boolean }>;
}
export interface MapMessage { id: string; home: Point | null; position: Point | null; ahead: Point | null; line: Point[]; trail: Point[]; alarm: boolean; old: boolean }

export interface Session { version: string; demo: boolean; setUp: boolean; loggedIn: boolean; hasUpdate: boolean }
export interface FlightSettings { floor: number; coldFloor: boolean; returnHeight: number; minHeadwind: number }
export interface Entries {
    drones: { id: string; name: string; type: string | null; model: string; light: boolean; found: number | null; battery: number | null }[];
    batteries: { id: number; type: string; label: string }[];
    flight: FlightSettings;
    zones: Record<string, string>;
}
export interface Mission { id: string; name: string }
export interface Connection {
    uavBosUrl: string; hasUavBosKey: boolean; diaryUrl: string; hasDiaryToken: boolean; diaryEntries: boolean; diaryProblem: string; place: string; isDemo: boolean;
}
export interface TestResult { name: string; ok: boolean; text: string }

export interface WayHome {
    time: number; distance: number; arrived: boolean; unjudged: boolean; used: number | null; headwind: number | null; windKnown: boolean; expected: number | null; cautious: number | null; excess: number | null; drone: number | null;
}
export interface Report {
    progress: string;
    locks: { type: string; time: number; excess: number }[];
    proof: { type: string; waysHome: number; against: number; neededAgainst: number; fast: number; neededFast: number; late: number; verdict: string }[];
    waysHome: { type: string; windSource: string | null; way: WayHome }[];
    batteries: { id: number; type: string; label: string; isFound: boolean; isNamed: boolean; mark: 'none' | 'good' | 'warning' | 'stop'; state: string; flights: number; more: number | null; uncertain: number | null; cycles: number | null; cycleLimit: number; retired: boolean }[];
    flights: { recording: number; part: number; time: number; drone: string; type: string; minutes: number; from: number; to: number; farthest: number; factor: number | null; battery: number | null; isFound: boolean }[];
}
export interface ReplayChoice { id: string; title: string; type: string }
export interface ReplayStep extends Statement {
    time: number; state: FlightState; percent: number; arrival: number | null; distance: number | null; floor: number; position: Point | null; ahead: Point | null; line: Point[] | null;
}
export interface Replay { title: string; note: string; type: string; steps: ReplayStep[]; trail: [number, number, number][] }
export interface Card { distances: number[]; base: number; rows: { upTo: number; perKilometre: number; percent: (number | null)[] }[] }

let onLogout = () => {};
export function setLogoutHandler(handler: () => void) { onLogout = handler; }
export const logout = () => onLogout();

/** Throws an Error with a text for the user */
export async function request<T = void>(method: 'GET' | 'POST' | 'PUT', path: string, body?: unknown): Promise<T> {
    const abort = new AbortController();
    const timer = setTimeout(() => abort.abort(), 60000);
    let response: Response;
    let text: string;
    try {
        response = await fetch(`/api${path}`, {
            method, signal: abort.signal, cache: 'no-store', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'flugzeit' },
            ...(body === undefined ? {} : { body: JSON.stringify(body) })
        });
        text = await response.text();
    } catch {
        throw new Error('Keine Verbindung zum Server.');
    } finally {
        clearTimeout(timer);
    }
    let data: unknown = null;
    try { data = text ? JSON.parse(text) : null; } catch { /* handled below */ }
    if (response.ok) return data as T;
    if (response.status === 401) onLogout();
    throw new Error((data as { error?: string } | null)?.error ?? `Der Server meldet einen Fehler (${response.status}).`);
}
export const get = <T>(path: string) => request<T>('GET', path);
export const post = <T = void>(path: string, body: unknown = {}) => request<T>('POST', path, body);
export const put = <T = void>(path: string, body: unknown = {}) => request<T>('PUT', path, body);
