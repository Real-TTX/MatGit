/* MatGit – the pages of a repository: the filter of the branch and tag dialog (data-ref-filter on a field, the rows carry data-ref-name), and a line of the code view
   marked when its number is in the address (#L12, the CSS draws :target; this only scrolls it into the middle). No HTML is ever written: only hidden is set. */
(function () {
  'use strict';

  document.querySelectorAll('[data-ref-filter]').forEach(function (field) {
    var list = document.querySelector(field.getAttribute('data-ref-filter'));
    if (!list) {
      return;
    }

    field.addEventListener('input', function () {
      var text = field.value.trim().toLowerCase();
      list.querySelectorAll('[data-ref-name]').forEach(function (row) {
        row.hidden = text.length > 0 && row.getAttribute('data-ref-name').toLowerCase().indexOf(text) < 0;
      });
    });

    // Enter opens the first branch or tag that is shown
    field.addEventListener('keydown', function (e) {
      if (e.key !== 'Enter') {
        return;
      }

      var first = list.querySelector('[data-ref-name]:not([hidden]) a');
      if (first) {
        e.preventDefault();
        first.click();
      }
    });
  });

  if (/^#L\d+$/.test(location.hash)) {
    var line = document.getElementById(location.hash.slice(1));
    if (line) {
      line.scrollIntoView({ block: 'center' });
    }
  }
})();
