const reduced = matchMedia('(prefers-reduced-motion: reduce)');
const eye = document.querySelector('.eye');
const canvas = document.querySelector('canvas');
const watchers = document.querySelector('.watchers');
const margins = document.querySelector('.margin-eyes');
const palette = getComputedStyle(document.documentElement);
const color = name => palette.getPropertyValue('--' + name).trim();

// Draw the dust once per viewport, independently of the moving SVG.
function paintSky() {
  const width = canvas.clientWidth;
  const height = canvas.clientHeight;
  const ratio = Math.min(devicePixelRatio, 2);
  canvas.width = width * ratio;
  canvas.height = height * ratio;
  const ctx = canvas.getContext('2d');
  ctx.scale(ratio, ratio);
  ctx.translate(width / 2, height / 2);
  const radius = eye.clientWidth / 2;
  const cyan = color('cyan');
  const sea = color('sea');
  const orange = color('orange');
  const navy = color('navy');

  ctx.save();
  ctx.scale(1.34, 1);
  const haze = ctx.createRadialGradient(0, 0, 0, 0, 0, radius * 1.8);
  haze.addColorStop(0, sea);
  haze.addColorStop(.32, navy);
  haze.addColorStop(1, color('black'));
  ctx.fillStyle = haze;
  ctx.fillRect(-width, -height, width * 2, height * 2);
  ctx.restore();

  // Keep the same sky when the mobile browser chrome resizes the viewport.
  let seed = 1216;
  function random() {
    seed = (1664525 * seed + 1013904223) >>> 0;
    return seed / 4294967296;
  }
  ctx.globalCompositeOperation = 'lighter';
  for (let i = 0; i < 3200; i++) {
    const angle = random() * Math.PI * 2;
    const distance = radius * (.86 + random() ** 2 * 1.8);
    const x = Math.cos(angle) * distance;
    const y = Math.sin(angle) * distance * .66;
    const size = random() ** 5;
    const bright = random() > .955;
    ctx.fillStyle = bright ? (random() < .38 ? orange : cyan) : sea;
    ctx.globalAlpha = (bright ? .94 : .38) * random() * radius / distance;
    ctx.beginPath();
    ctx.arc(x, y, .28 + size * (bright ? 1.2 : .55), 0, Math.PI * 2);
    ctx.fill();
    if (bright && size > .38) {
      ctx.globalAlpha *= .12;
      ctx.beginPath();
      ctx.arc(x, y, size * 4, 0, Math.PI * 2);
      ctx.fill();
    }
  }
}

// The lid moves over the iris. At rest its proportions match the app icon.
function aperture(open) {
  const top = 36 - 340 * open;
  const bottom = 36 + 268 * open;
  return `M-250 0 Q0 ${top} 250 0 Q0 ${bottom} -250 0Z`;
}

function createWatcher(container, index) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '-250 -160 500 320');
  svg.setAttribute('aria-hidden', 'true');
  svg.classList.add('watcher');
  svg.innerHTML = `
    <clipPath id="cut-${index}"><path d="${aperture(1)}"/></clipPath>
    <g clip-path="url(#cut-${index})">
      <rect x="-250" y="-160" width="500" height="320" fill="url(#aqua)"/>
      <g class="iris">
        <circle r="126" fill="var(--midnight)"/>
        <use href="#branch"/>
      </g>
    </g>`;
  container.append(svg);
  return { svg, lid: svg.querySelector('path'), gaze: svg.querySelector('.iris') };
}

const backgroundStyles = [
  // Width in percent and peak opacity.
  [8, .28], [10, .24], [5, .2], [6, .18],
  [7, .23], [5, .16], [4, .18], [5, .19]
];
const backgroundEyes = watchers ? backgroundStyles.map(([size, opacity], index) => {
  const watcher = createWatcher(watchers, index);
  watcher.svg.style.setProperty('--size', size + '%');
  watcher.opacity = opacity;
  return watcher;
}) : [];

const trackedEyes = margins
  ? ['top left', 'top right', 'bottom left', 'bottom right'].map((corner, index) => {
      const watcher = createWatcher(margins, index);
      watcher.svg.classList.add(...corner.split(' '));
      return watcher;
    })
  : [{ svg: eye, lid: eye.querySelector('#lid'), gaze: eye.querySelector('#gaze') }];

const searchEye = document.querySelector('.search-eye');
if (searchEye) trackedEyes.push(createWatcher(searchEye, trackedEyes.length));
const following = new Set(trackedEyes);

// Smoothstep ramps let the upper and lower lids meet without a hard cut.
function ramp(time, start, duration) {
  const t = Math.max(0, Math.min(1, (time - start) / duration));
  return t * t * (3 - 2 * t);
}

function animate(duration, draw, done) {
  const start = performance.now();
  function frame(now) {
    if (reduced.matches) return;
    const elapsed = Math.min(now - start, duration);
    draw(elapsed);
    if (elapsed < duration) requestAnimationFrame(frame);
    else done?.();
  }
  frame(start);
}

function nextBlink(watcher) {
  watcher.timer = setTimeout(() => {
    animate(310, t => {
      watcher.lid.setAttribute('d', aperture(1 - ramp(t, 0, 95) + ramp(t, 120, 190)));
    }, () => nextBlink(watcher));
  }, 4200 + Math.random() * 4800);
}

function placeEye({ svg }, resizing = false) {
  if (!resizing) svg.style.setProperty('--angle', (Math.random() * 130 - 65) + 'deg');
  const box = svg.getBoundingClientRect();
  const scene = watchers.getBoundingClientRect();
  const gap = 10;
  const minX = scene.left + gap;
  const minY = scene.top + gap;
  const maxX = scene.right - box.width - gap;
  const maxY = scene.bottom - box.height - gap;
  if (!box.width || maxX < minX || maxY < minY) return false;
  const blocked = [...document.querySelectorAll('.intro, nav a'), ...Array.from(following, item => item.svg)]
    .filter(element => element !== svg)
    .map(element => element.getBoundingClientRect());
  // Test the rotated bounds in screen coordinates, keeping valid positions on resize.
  for (let attempt = 0; attempt < 40; attempt++) {
    const keep = resizing && attempt === 0;
    const x = keep ? box.left : minX + Math.random() * (maxX - minX);
    const y = keep ? box.top : minY + Math.random() * (maxY - minY);
    if (x < minX || x > maxX || y < minY || y > maxY) continue;
    if (blocked.some(rect => x < rect.right + gap && x + box.width > rect.left - gap &&
        y < rect.bottom + gap && y + box.height > rect.top - gap)) continue;
    svg.style.visibility = '';
    if (keep) return true;
    svg.style.left = (x - scene.left + box.width / 2) / scene.width * 100 + '%';
    svg.style.top = (y - scene.top + box.height / 2) / scene.height * 100 + '%';
    return true;
  }
  return false;
}

function peek(watcher) {
  if (!placeEye(watcher)) {
    watcher.timer = setTimeout(() => peek(watcher), 3000);
    return;
  }
  following.add(watcher);
  watcher.x = watcher.y = 0;
  watcher.gaze.removeAttribute('transform');
  aimAtPointer(watcher);
  if (!moving) follow();
  const opening = 2400 + Math.random() * 900;
  const hold = 1200 + Math.random() * 1600;
  const closing = 1700 + Math.random() * 600;
  const duration = opening + hold + closing;
  animate(duration, t => {
    const open = ramp(t, 0, opening) * ramp(duration - t, 0, closing);
    watcher.lid.setAttribute('d', aperture(open));
    // Let the first sliver show before the lids are fully apart.
    const light = ramp(t, 0, opening * .55) * ramp(duration - t, 0, closing * .55);
    watcher.svg.style.opacity = light * watcher.opacity;
  }, () => {
    following.delete(watcher);
    watcher.timer = setTimeout(() => peek(watcher), 8400 + Math.random() * 12000);
  });
}

function start() {
  trackedEyes.forEach((watcher, index) => {
    clearTimeout(watcher.timer);
    watcher.x = watcher.y = watcher.targetX = watcher.targetY = 0;
    watcher.gaze.removeAttribute('transform');
    if (reduced.matches) {
      watcher.lid.setAttribute('d', aperture(1));
      return;
    }
    if (margins) {
      const delay = index * 140;
      animate(delay + 1600, t => {
        watcher.lid.setAttribute('d', aperture(ramp(t, delay, 1600)));
      }, () => nextBlink(watcher));
    } else {
      animate(1610, t => {
        const open = .78 * (ramp(t, 200, 680) - ramp(t, 940, 145)) + ramp(t, 1140, 470);
        watcher.lid.setAttribute('d', aperture(open));
      }, () => nextBlink(watcher));
    }
  });
  backgroundEyes.forEach((watcher, i) => {
    clearTimeout(watcher.timer);
    following.delete(watcher);
    watcher.svg.style.opacity = 0;
    if (!reduced.matches) watcher.timer = setTimeout(() => peek(watcher), 1600 + i * 1950);
  });
}

let moving = false;
function follow() {
  moving = false;
  if (reduced.matches) return;
  for (const watcher of following) {
    const dx = watcher.targetX - watcher.x;
    const dy = watcher.targetY - watcher.y;
    if (Math.hypot(dx, dy) <= .05) continue;
    watcher.x += dx * .17;
    watcher.y += dy * .17;
    watcher.gaze.setAttribute('transform', `translate(${watcher.x} ${watcher.y})`);
    moving = true;
  }
  if (moving) requestAnimationFrame(follow);
}

let pointer;
function aimAtPointer(watcher) {
  // Both the viewBox and the iris are centered at (0, 0). Undo the eye's
  // rotation before choosing the direction of travel inside its lids.
  const matrix = watcher.svg.getScreenCTM();
  if (!pointer || !matrix || (!matrix.a && !matrix.b)) {
    watcher.targetX = watcher.targetY = 0;
    return;
  }
  const { x, y } = pointer.matrixTransform(matrix.inverse());
  if (trackedEyes.includes(watcher)) {
    const distance = Math.hypot(x, y, 200);
    watcher.targetX = 67 * x / distance;
    watcher.targetY = 35 * y / distance;
    return;
  }
  const distance = Math.hypot(x / 67, y / 35, 3);
  watcher.targetX = x / distance;
  watcher.targetY = y / distance;
}

let returnTimer;
function aim(event) {
  clearTimeout(returnTimer);
  pointer = event && new DOMPoint(event.clientX, event.clientY);
  if (reduced.matches) return;
  for (const watcher of following) aimAtPointer(watcher);
  if (!moving) follow();
}

window.addEventListener('pointermove', aim);
window.addEventListener('pointerdown', aim);
document.documentElement.addEventListener('pointerleave', event => {
  returnTimer = setTimeout(() => aim(), event.pointerType === 'touch' ? 1000 : 0);
});
window.addEventListener('blur', () => aim());
reduced.addEventListener('change', start);
if (canvas) new ResizeObserver(() => {
  paintSky();
  for (const watcher of backgroundEyes) {
    if (following.has(watcher) && !placeEye(watcher, true)) watcher.svg.style.visibility = 'hidden';
  }
  for (const watcher of following) aimAtPointer(watcher);
  if (!moving) follow();
}).observe(canvas);
start();
