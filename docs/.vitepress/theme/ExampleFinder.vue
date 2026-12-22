<script setup lang="ts">
import { computed, ref } from 'vue';
import { useData, withBase } from 'vitepress';
import { topics, examples } from './examples';

const { lang } = useData();
const es = computed(() => lang.value === 'es-MX');
const t = (en: string, spanish: string) => es.value ? spanish : en;
const query = ref('');
const topic = ref('');
const normalize = (text: string) => text.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
const index = examples.map(([category, path, en, spanish, terms]) =>
  normalize([path, en, spanish, terms, ...topics[category]].join(' '))
);
const results = computed(() => {
  const words = normalize(query.value.trim()).split(/\s+/);
  return examples.filter(([category], i) =>
    (!topic.value || category === topic.value) && words.every(word => index[i].includes(word))
  );
});

function reset() {
  topic.value = '';
  query.value = '';
}

function href(path: string) {
  const [page, id] = path.split('#');
  return withBase(t('/', '/es/') + page + '.html' + (id ? '#' + id : ''));
}
</script>

<template>
  <div class="finder" role="search" :aria-label="t('Find examples', 'Buscar ejemplos')">
    <div class="controls">
      <label>
        {{ t('Search examples', 'Buscar ejemplos') }}
        <input v-model="query" type="search" :placeholder="t('Try SQLite or Android', 'Prueba con SQLite o Android')">
      </label>
      <label>
        {{ t('Topic', 'Tema') }}
        <select v-model="topic">
          <option value="">{{ t('All topics', 'Todos los temas') }}</option>
          <option v-for="(name, key) in topics" :key="key" :value="key">{{ t(name[0], name[1]) }}</option>
        </select>
      </label>
    </div>
    <div class="summary">
      <span role="status" aria-live="polite">{{ results.length }} {{ t('of', 'de') }} {{ examples.length }} {{ t('guides', 'guías') }}</span>
      <button v-if="query || topic" type="button" @click="reset">{{ t('Clear filters', 'Quitar filtros') }}</button>
    </div>
    <ul v-if="results.length" class="matches">
      <li v-for="[category, path, en, spanish, terms] in results" :key="path">
        <a :href="href(path)">
          <span class="group">{{ t(topics[category][0], topics[category][1]) }}</span>
          <strong>{{ t(en, spanish) }}</strong>
          <small>{{ terms }}</small>
        </a>
      </li>
    </ul>
    <p v-else>{{ t('Try a shorter search or select all topics.', 'Acorta la búsqueda o selecciona todos los temas.') }}</p>
  </div>
</template>

<style scoped>
.finder { margin: 18px 0 32px; }
.controls, .matches { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 235px), 1fr)); gap: 12px; }
label, button, .summary { font-size: 14px; font-weight: 600; }
input, select {
  display: block;
  margin-top: 4px;
  padding: 9px 12px;
  width: 100%;
  min-height: 46px;
  font: inherit;
  font-weight: 400;
  color: var(--vp-c-text-1);
  background: var(--vp-c-bg-alt);
  border: 1px solid var(--vp-c-divider);
  border-radius: 8px;
}
select { appearance: auto; cursor: pointer; }
:where(input, select, button, a):focus-visible { outline: 2px solid var(--vp-c-brand-1); outline-offset: 2px; }
.summary { display: flex; justify-content: space-between; margin: 10px 0; color: var(--vp-c-text-2); }
button, .group { color: var(--vp-c-brand-1); }
button:hover { text-decoration: underline; }
.matches { list-style: none; padding: 0; margin: 0; }
.matches li { margin: 0; min-width: 0; }
.matches a {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 15px;
  height: 100%;
  color: var(--vp-c-text-1);
  border: 1px solid var(--vp-c-divider);
  border-radius: 10px;
  text-decoration: none;
  line-height: 1.45;
  overflow-wrap: anywhere;
}
.matches a:hover { border-color: var(--vp-c-brand-1); background: var(--vp-c-brand-soft); }
.group { font-size: 12px; font-weight: 600; }
small { margin-top: auto; font-size: 13px; color: var(--vp-c-text-2); font-weight: 400; }
</style>
