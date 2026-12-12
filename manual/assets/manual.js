// オフラインの file:// でも使えるよう、本文の取得や外部ライブラリを使わない。
(() => {
  'use strict';
  // 日英の HTML で共用する。画面に出す文だけ、ページの言語で選ぶ。
  const language = document.documentElement.lang === 'en' ? 'en' : 'ja';
  const texts = {
    ja: {
      hint: '語句を入力すると、該当する章を表示します。',
      found: (found, total) => `${found} / ${total} 章を表示（空白区切りで絞り込み）`
    },
    en: {
      hint: 'Type words to show the matching chapters.',
      found: (found, total) => `Showing ${found} of ${total} chapters (separate words with spaces to narrow down)`
    }
  }[language];
  const search = document.querySelector('#manual-search');
  const chapters = [...document.querySelectorAll('main > section')];
  const links = [...document.querySelectorAll('.toc a')];
  const count = document.querySelector('#search-status');
  const empty = document.querySelector('#no-results');
  const normalize = value => value.normalize('NFKC').toLocaleLowerCase(language).replace(/\s+/g, ' ').trim();
  const index = chapters.map(section => normalize(section.textContent));
  function filter() {
    const words = normalize(search.value).split(' ').filter(Boolean);
    let found = 0;
    chapters.forEach((section, i) => {
      const match = words.every(word => index[i].includes(word));
      section.hidden = !match;
      if (match) found++;
      links[i].hidden = !match;
    });
    empty.hidden = found !== 0;
    count.textContent = words.length ? texts.found(found, chapters.length) : texts.hint;
  }
  search.addEventListener('input', filter);
  search.addEventListener('keydown', event => {
    if (event.key === 'Escape') { search.value = ''; filter(); }
  });
  // 検索中の別の導線から移動しても、リンク先を必ず開く。
  document.querySelectorAll('a[href^="#"]').forEach(link => link.addEventListener('click', () => {
    const target = document.getElementById(link.getAttribute('href').slice(1));
    if (target?.closest('section')?.hidden) { search.value = ''; filter(); }
  }));
  window.addEventListener('hashchange', () => {
    const target = document.getElementById(location.hash.slice(1));
    if (target?.closest('section')?.hidden) { search.value = ''; filter(); target.scrollIntoView(); }
  });
  const dialog = document.querySelector('#image-viewer');
  const preview = dialog.querySelector('img');
  const caption = dialog.querySelector('p');
  document.querySelectorAll('figure a.image-link').forEach(link => link.addEventListener('click', event => {
    if (typeof dialog.showModal !== 'function') return;
    event.preventDefault();
    preview.src = link.href;
    preview.alt = link.querySelector('img').alt;
    caption.textContent = link.closest('figure').querySelector('figcaption').textContent;
    dialog.showModal();
  }));
  dialog.querySelector('button').addEventListener('click', () => dialog.close());
  dialog.addEventListener('click', event => { if (event.target === dialog) dialog.close(); });
  document.querySelector('#print-manual').addEventListener('click', () => {
    search.value = ''; filter(); window.print();
  });
  let foldedForPrint = [];
  window.addEventListener('beforeprint', () => {
    search.value = ''; filter();
    foldedForPrint = [...document.querySelectorAll('details:not([open])')];
    foldedForPrint.forEach(detail => { detail.open = true; });
  });
  window.addEventListener('afterprint', () => {
    foldedForPrint.forEach(detail => { detail.open = false; });
    foldedForPrint = [];
  });
  if ('IntersectionObserver' in window) {
    const observer = new IntersectionObserver(entries => entries.forEach(entry => {
      if (!entry.isIntersecting) return;
      links.forEach(link => {
        if (link.hash === '#' + entry.target.id) link.setAttribute('aria-current', 'location');
        else link.removeAttribute('aria-current');
      });
    }), {rootMargin: '-5% 0px -70% 0px'});
    chapters.forEach(section => observer.observe(section));
  }
})();
