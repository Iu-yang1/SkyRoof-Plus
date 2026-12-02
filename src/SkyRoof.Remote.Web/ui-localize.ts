import ts from 'typescript';
import type { Plugin } from 'vite';
import catalog from './src/ui-catalog.json';

const keys = new Set([...Object.keys(catalog.zh), ...Object.keys(catalog.en)]);
const displayAttributes = new Set(['title', 'placeholder', 'aria-label', 'alt', 'label']);
const statusNames = new Set(['status', 'error', 'notice', 'statusText', 'feedback', 'stateText']);
const normalize = (text: string) => text.trim().replace(/\s+/g, ' ');
const known = (text: string) => keys.has(normalize(text));
const attributeName = (node: ts.JsxAttribute) => ts.isIdentifier(node.name) ? node.name.text : '';
const sourcePrinter = ts.createPrinter({ newLine: ts.NewLineKind.LineFeed });

// Compile only presentation strings, never state, JSON, request payloads,
// enum values, messages, callsigns, frequencies or protocol command names.
export function localizeSource(code: string, fileName: string): string {
  const source = ts.createSourceFile(fileName, code, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const result = ts.transform(source, [context => {
    const f = context.factory;
    const translate = (value: string) => f.createCallExpression(
      f.createIdentifier('__skyroofUiText'), undefined, [f.createStringLiteral(normalize(value))]);
    function displayExpression(expression: ts.Expression): ts.Expression {
      if (ts.isStringLiteral(expression) && known(expression.text)) return translate(expression.text);
      if (ts.isConditionalExpression(expression)) return f.updateConditionalExpression(
        expression, expression.condition, expression.questionToken, displayExpression(expression.whenTrue),
        expression.colonToken, displayExpression(expression.whenFalse));
      if (ts.isIdentifier(expression) && statusNames.has(expression.text))
        return f.createCallExpression(f.createIdentifier('__skyroofUiStatus'), undefined, [expression]);
      if (ts.isPropertyAccessExpression(expression) && statusNames.has(expression.name.text))
        return f.createCallExpression(f.createIdentifier('__skyroofUiStatus'), undefined, [expression]);
      return expression;
    }
    function preserveOption(node: ts.JsxElement): ts.JsxElement {
      const opening = node.openingElement;
      if (opening.tagName.getText(source) !== 'option' || node.children.length !== 1 ||
          !ts.isJsxText(node.children[0]) || !known(node.children[0].text) ||
          opening.attributes.properties.some(p => ts.isJsxAttribute(p) && attributeName(p) === 'value')) return node;
      const attributes = f.updateJsxAttributes(opening.attributes, [...opening.attributes.properties,
        f.createJsxAttribute(f.createIdentifier('value'), f.createStringLiteral(normalize(node.children[0].text)))]);
      return f.updateJsxElement(node, f.updateJsxOpeningElement(opening, opening.tagName, opening.typeArguments, attributes),
        node.children, node.closingElement);
    }
    const visit: ts.Visitor = node => {
      if (ts.isJsxText(node) && known(node.text)) {
        let value: ts.Expression = translate(node.text);
        if (/^[ \t]/.test(node.text)) value = f.createAdd(f.createStringLiteral(' '), value);
        if (/[ \t]$/.test(node.text)) value = f.createAdd(value, f.createStringLiteral(' '));
        return f.createJsxExpression(undefined, value);
      }
      if (ts.isJsxAttribute(node) && displayAttributes.has(attributeName(node)) &&
          node.initializer && ts.isStringLiteral(node.initializer) && known(node.initializer.text))
        return f.updateJsxAttribute(node, node.name, f.createJsxExpression(undefined, translate(node.initializer.text)));
      if (ts.isJsxExpression(node) && node.expression &&
          (!ts.isJsxAttribute(node.parent) || displayAttributes.has(attributeName(node.parent))))
        return f.updateJsxExpression(node, ts.visitNode(displayExpression(node.expression), visit, ts.isExpression));
      if (ts.isJsxElement(node)) return ts.visitEachChild(preserveOption(node), visit, context);
      if (ts.isFunctionDeclaration(node) && node.name && /^[A-Z]/.test(node.name.text) && node.body) {
        const body = ts.visitEachChild(node.body, visit, context);
        const subscription = f.createExpressionStatement(f.createCallExpression(
          f.createIdentifier('__useSkyroofUiLanguage'), undefined, []));
        return f.updateFunctionDeclaration(node, node.modifiers, node.asteriskToken, node.name,
          node.typeParameters, node.parameters, node.type, f.updateBlock(body, [subscription, ...body.statements]));
      }
      return ts.visitEachChild(node, visit, context);
    };
    return root => {
      const transformed = ts.visitEachChild(root, visit, context);
      const imports = f.createImportDeclaration(undefined, f.createImportClause(false, undefined,
        f.createNamedImports([
          f.createImportSpecifier(false, f.createIdentifier('uiText'), f.createIdentifier('__skyroofUiText')),
          f.createImportSpecifier(false, f.createIdentifier('uiStatus'), f.createIdentifier('__skyroofUiStatus')),
          f.createImportSpecifier(false, f.createIdentifier('useUiLanguage'), f.createIdentifier('__useSkyroofUiLanguage'))
        ])), f.createStringLiteral('./ui-language'));
      return f.updateSourceFile(transformed, [imports, ...transformed.statements]);
    };
  }]);
  try { return sourcePrinter.printFile(result.transformed[0]); }
  finally { result.dispose(); }
}

export function uiLocalization(): Plugin {
  return {
    name: 'skyroof-ui-localization',
    enforce: 'pre',
    transform(code, id) {
      const file = id.split('?')[0].replaceAll('\\', '/');
      if (!/\/src\/[^/]+\.tsx$/.test(file) || /\/(UiLanguagePicker|main)\.tsx$/.test(file)) return;
      return { code: localizeSource(code, file), map: null };
    }
  };
}
