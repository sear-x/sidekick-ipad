// The default afternoon, with pictures that take 700 ms to arrive (a track change while the art is still loading).
import base from './default.mjs';
export default () => { const s = base(); s.assets = { ...s.assets, artDelayMs: 700 }; return s; };
