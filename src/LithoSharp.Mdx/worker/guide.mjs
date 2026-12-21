import path from 'node:path';
import {visit} from 'unist-util-visit';

export default function guide({root, links, basePath, anchors}) {
  return (tree, file) => {
    const source = path.relative(root, file.path).split(path.sep).join('/');
    const bindings = new Set();
    visit(tree, 'mdxjsEsm', node => {
      for (const statement of node.data?.estree?.body ?? []) {
        for (const item of statement.specifiers ?? []) bindings.add(item.local?.name);
        for (const declaration of statement.declaration?.declarations ?? []) bindings.add(declaration.id?.name);
        bindings.add(statement.declaration?.id?.name);
      }
    });
    function rewrite(value, position, mark) {
      const offset = position.start.offset;
      const literal = file.value.slice(offset, position.end.offset);
      const separator = literal.lastIndexOf('](');
      const local = Math.max(0, literal.indexOf(value, separator < 0 ? 0 : separator + 2));
      mark(String(offset + local));
      if (value.startsWith('//') || /^[a-z][a-z0-9+.-]*:/iu.test(value)) return value;
      if (value.startsWith('/')) return value.startsWith(basePath) ? value : basePath + value.slice(1);
      if (!/\.mdx?(?:[?#]|$)/iu.test(value)) return value;
      const url = new URL(value, 'https://source.invalid/' + source.split('/').map(encodeURIComponent).join('/'));
      const destination = links[decodeURIComponent(url.pathname.slice(1))];
      if (typeof destination !== 'string') {
        const lines = literal.slice(0, local).split('\n');
        file.fail('Missing document ' + value, {
          line: position.start.line + lines.length - 1,
          column: lines.length === 1 ? position.start.column + local : lines.at(-1).length + 1,
          offset: offset + local
        });
      }
      return destination + url.search + url.hash;
    }
    visit(tree, node => {
      if (node.type === 'heading') {
        if (node.depth === 1) node.depth = 2;
        const id = anchors[source]?.[node.position.start.line];
        if (id) {
          node.data ??= {};
          node.data.hProperties = {...node.data.hProperties, id};
        }
      }
      if (['link', 'image', 'definition'].includes(node.type)) {
        node.url = rewrite(node.url, node.position, offset => {
          node.data ??= {};
          node.data.hProperties = {...node.data.hProperties, 'data-ls-offset': offset};
        });
      }
      if (node.type !== 'mdxJsxFlowElement' && node.type !== 'mdxJsxTextElement') return;
      if (!bindings.has(node.name)) {
        if (node.name === 'Callout') node.name = 'Admonition';
        if (node.name === 'Tab') node.name = 'TabItem';
        if (node.name === 'Table') node.name = 'table';
        if (node.name === 'h1') node.name = 'h2';
      }
      const target = node.attributes.find(attr => ['href', 'src', 'to'].includes(attr.name));
      if (typeof target?.value === 'string') {
        target.value = rewrite(target.value, target.position, offset => {
          node.attributes.push({type: 'mdxJsxAttribute', name: 'data-ls-offset', value: offset});
        });
      }
    });
  };
}
