// The draft is isolated until Apply. The table, board, and preview use the same matcher.
function group(match = 'all', children = []) {
  return {match, children};
}

function rule(field = '', operator = 'equals', value = '') {
  return {field, operator, value};
}

let extraFilter = group();
let draftFilter;
let filterFields;

const operatorLabels = {
  equals: 'is',
  notEquals: 'is not',
  contains: 'contains',
  notContains: 'does not contain',
  startsWith: 'starts with',
  endsWith: 'ends with'
};

function exampleFilter() {
  return group('all', [
    rule('project', 'equals', 'Billing'),
    group('any', [rule('state', 'equals', '2'), rule('owner', 'equals', '@me')])
  ]);
}

function currentFilter() {
  const quick = ['project', 'state', 'owner']
    .filter(field => view[field] !== null)
    .map(field => rule(field, 'equals', String(view[field])));
  if (!quick.length) return extraFilter;
  if (extraFilter.match === 'all') return group('all', [...quick, ...extraFilter.children]);
  return group('all', [...quick, extraFilter]);
}

function commitFilter(filter) {
  Object.assign(view, {project: null, owner: null, state: null});
  if (filter.match === 'any') {
    extraFilter = filter;
    return;
  }
  // Simple top-level conditions remain toggleable from the dashboard.
  const remaining = filter.children.filter(term => {
    if (!['project', 'state', 'owner'].includes(term.field) || term.operator !== 'equals' ||
        term.value === '@me' || view[term.field] !== null) return true;
    view[term.field] = term.field === 'state' ? Number(term.value) : term.value;
    return false;
  });
  extraFilter = group('all', remaining);
}

function matchesGroup(row, node) {
  if (node.children) {
    if (!node.children.length) return true;
    const matches = term => matchesGroup(row, term);
    return node.match === 'all' ? node.children.every(matches) : node.children.some(matches);
  }
  const actual = String(row[node.field]);
  const expected = node.field === 'owner' && node.value === '@me' ? 'Maya' : node.value;
  if (node.operator === 'equals') return actual === expected;
  if (node.operator === 'notEquals') return actual !== expected;
  const text = actual.toLowerCase();
  const pattern = expected.toLowerCase();
  switch (node.operator) {
    case 'contains': return text.includes(pattern);
    case 'notContains': return !text.includes(pattern);
    case 'startsWith': return text.startsWith(pattern);
    case 'endsWith': return text.endsWith(pattern);
    default: return false;
  }
}

function ruleCount(node) {
  return node.children ? node.children.reduce((sum, child) => sum + ruleCount(child), 0) : 1;
}

function filterText(node) {
  if (node.children) {
    const join = node.match === 'all' ? ' and ' : ' or ';
    return node.children.map(child => {
      const phrase = filterText(child);
      return child.children?.length > 1 ? '(' + phrase + ')' : phrase;
    }).join(join);
  }
  const field = filterFields[node.field];
  const value = field.values?.get(node.value) ?? '“' + node.value + '”';
  return field.label + ' ' + operatorLabels[node.operator] + ' ' + value;
}

function renderFilterSummary() {
  const count = ruleCount(currentFilter());
  $('filter-count').hidden = !count;
  $('filter-count').textContent = count;
  if (extraFilter.children.length) {
    const button = document.createElement('button');
    button.id = 'edit-expression';
    button.textContent = filterText(extraFilter);
    button.title = 'Edit filter: ' + button.textContent;
    $('filters').append(button);
  }
}

function draftAt(path) {
  return path ? path.split('.').reduce((node, index) => node.children[Number(index)], draftFilter) : draftFilter;
}

function filterProblem(node, root = true) {
  if (!node.children) {
    if (!node.field) return 'Choose a field for each condition.';
    if (!node.value.trim()) return 'Enter a value for ' + filterFields[node.field].label + '.';
    return '';
  }
  if (!root && !node.children.length) return 'Add a condition to the empty group or remove it.';
  for (const child of node.children) {
    const problem = filterProblem(child, false);
    if (problem) return problem;
  }
  return '';
}

function selectControl(entries, value, part, path, label) {
  const options = Array.from(entries, ([key, text]) =>
    '<option value="' + escapeText(key) + '"' + (key === value ? ' selected' : '') + '>' + escapeText(text) + '</option>'
  );
  return '<select aria-label="' + label + '" data-path="' + path + '" data-part="' + part + '">' +
    options.join('') + '</select>';
}

function removeButton(path, label) {
  return '<button class="remove-rule" data-action="remove" data-path="' + path +
    '" aria-label="Remove ' + label + '" title="Remove ' + label + '">' + icon('x') + '</button>';
}

function conditionRow(term, path) {
  const choices = Object.entries(filterFields).map(([key, field]) => [key, field.label]);
  const field = filterFields[term.field];
  let parts = selectControl([['', 'Choose field…'], ...choices], term.field, 'field', path, 'Field');
  if (field) {
    parts += selectControl(field.operators.map(key => [key, operatorLabels[key]]), term.operator,
      'operator', path, 'Comparison for ' + field.label);
    parts += field.values
      ? selectControl([['', 'Choose value…'], ...field.values], term.value, 'value', path, field.label + ' value')
      : '<input type="text" aria-label="Title value" data-path="' + path +
        '" data-part="value" value="' + escapeText(term.value) + '" placeholder="Enter text…" autocomplete="off">';
  }
  return '<div class="rule-row">' + parts + removeButton(path, 'condition') + '</div>';
}

function groupEditor(node, path = '', depth = 1) {
  const join = node.match === 'all' ? 'AND' : 'OR';
  const lines = node.children.map((term, index) => {
    const child = path ? path + '.' + index : String(index);
    return term.children ? groupEditor(term, child, depth + 1) : conditionRow(term, child);
  });
  const matchMenu = selectControl([['all', 'all'], ['any', 'any']], node.match, 'match', path,
    path ? 'Match rules in this group' : 'Match rules in the filter');
  const matchLabel = path ? 'of these conditions' : 'of the following';
  let content = lines.join('<div class="join-label">' + join + '</div>');
  if (!lines.length) {
    content = '<div class="empty-rules">' + (path ? 'Add a condition to this group.' :
      'All issues in this view match. Add a condition to narrow the list.') + '</div>';
  }
  const availableFields = Object.entries(filterFields).map(([key, field]) => [key, field.label]);
  const addCondition = '<label class="add-condition">' + icon('plus') +
    selectControl([['', 'Add condition'], ...availableFields], '', 'add', path, 'Add condition by field') + '</label>';
  const addGroup = '<button data-action="group" data-path="' + path + '">' + icon('group') + 'Add group</button>';
  return '<div class="rule-group' + (path ? ' subgroup' : '') + '"><div class="group-head">Match ' +
    matchMenu + ' ' + matchLabel + (path ? removeButton(path, 'group') : '') + '</div>' + content +
    '<div class="group-actions">' + addCondition + (depth < 3 ? addGroup : '') + '</div></div>';
}

function updatePreview() {
  const problem = filterProblem(draftFilter);
  $('apply-filter').disabled = Boolean(problem);
  $('clear-rules').disabled = !draftFilter.children.length;
  const total = $('preview-total');
  const list = $('preview-list');
  if (problem) {
    total.textContent = 'Incomplete filter';
    list.innerHTML = '<p class="preview-note">' + escapeText(problem) + '</p>';
    return;
  }
  const rows = filteredRows(draftFilter);
  const scopeCount = rowsInView().filter(matchesSearch).length;
  total.innerHTML = '<strong>' + rows.length + '</strong> of ' + scopeCount + (scopeCount === 1 ? ' issue' : ' issues');
  list.innerHTML = rows.slice(0, 4).map(row =>
    '<button class="preview-row" data-issue="' + row.id + '"><span><small class="issue-number">' +
    issueNumber(row) + '</small>' + stateBadge(row.state) + '</span><strong>' +
    escapeText(row.title) + '</strong></button>'
  ).join('');
  if (rows.length > 4) list.innerHTML += '<p class="preview-note">+ ' + (rows.length - 4) + ' more in the view</p>';
  if (!rows.length) list.innerHTML = '<p class="preview-note">No issues match. Adjust a condition or remove it.</p>';
}

function drawRules(focusSelector) {
  $('rule-tree').innerHTML = groupEditor(draftFilter);
  updatePreview();
  if (focusSelector) $('rule-tree').querySelector(focusSelector)?.focus();
}

function openFilters(filter = currentFilter()) {
  draftFilter = structuredClone(filter);
  $('filter-scope').textContent = $('heading').textContent;
  drawRules();
  $('filter-dialog').showModal();
  $('filter-title').focus();
}

function initializeFilters() {
  const equality = ['equals', 'notEquals'];
  filterFields = {
    project: {label: 'Project', operators: equality, values: new Map(projectNames.map(name => [name, name]))},
    state: {label: 'State', operators: equality, values: new Map(states.map((name, n) => [String(n), name]))},
    owner: {label: 'Assignee', operators: equality, values: new Map([['@me', 'Me (Maya)'], ...personNames.map(name => [name, name])])},
    title: {label: 'Title', operators: ['contains', 'notContains', 'startsWith', 'endsWith', ...equality]}
  };
  const tree = $('rule-tree');
  tree.addEventListener('change', event => {
    if (event.target.tagName !== 'SELECT') return;
    const {part, path} = event.target.dataset;
    const node = draftAt(path);
    if (part === 'add') {
      const field = event.target.value;
      if (!field) return;
      const childPath = path ? path + '.' + node.children.length : String(node.children.length);
      node.children.push(rule(field, filterFields[field].operators[0]));
      drawRules('[data-part="value"][data-path="' + childPath + '"]');
      return;
    }
    node[part] = event.target.value;
    if (part === 'field') {
      node.operator = filterFields[node.field]?.operators[0] ?? 'equals';
      node.value = '';
    }
    if (part === 'field' || part === 'match') drawRules('[data-path="' + path + '"][data-part="' + part + '"]');
    else updatePreview();
  });
  tree.addEventListener('input', event => {
    if (event.target.tagName !== 'INPUT') return;
    draftAt(event.target.dataset.path).value = event.target.value;
    updatePreview();
  });
  tree.addEventListener('click', event => {
    const button = event.target.closest('button');
    if (!button) return;
    const {action, path} = button.dataset;
    if (action === 'remove') {
      const indices = path.split('.');
      const index = Number(indices.pop());
      const parent = indices.join('.');
      draftAt(parent).children.splice(index, 1);
      drawRules('[data-part="add"][data-path="' + parent + '"]');
      return;
    }
    const node = draftAt(path);
    const child = path ? path + '.' + node.children.length : String(node.children.length);
    node.children.push(group('any'));
    drawRules('[data-part="add"][data-path="' + child + '"]');
  });
  $('clear-rules').addEventListener('click', () => {
    draftFilter = group();
    drawRules('[data-part="add"]');
  });
  $('apply-filter').addEventListener('click', () => {
    if (filterProblem(draftFilter)) return;
    commitFilter(draftFilter);
    render();
    $('filter-dialog').close();
  });
  $('filter-dialog').addEventListener('close', () => {
    if ($('filter-dialog').open) return;
    draftFilter = null;
    $('open-filters').focus({preventScroll:true});
  });
}
