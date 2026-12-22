#!/usr/bin/env python3
"""Development-only inventory and verification of sing-box presentation catalogs."""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / 'src/TunnelTree.App'
SECTIONS = {'endpoints': 'Endpoint', 'inbounds': 'Inbound', 'outbounds': 'Outbound'}


def unique_object(pairs):
    obj = {}
    for key, value in pairs:
        if key in obj:
            raise ValueError(f'duplicate JSON key: {key}')
        obj[key] = value
    return obj


def load(path):
    return json.loads(path.read_text(encoding='utf-8-sig'), object_pairs_hook=unique_object)


def escape(key):
    return key.replace('~', '~0').replace('/', '~1')


def all_properties(schema):
    result = collections.defaultdict(list)

    def walk(node, pointer):
        if isinstance(node, dict):
            props = node.get('properties')
            if isinstance(props, dict):
                for name, value in props.items():
                    sample = {'pointer': pointer + '/properties/' + escape(name)}
                    if isinstance(value, dict):
                        for k in ('type', '$ref', 'enum', 'const', 'x-tag-reference'):
                            if k in value:
                                sample[k] = value[k]
                    result[name].append(sample)
            for k, value in node.items():
                walk(value, pointer + '/' + escape(k))
        elif isinstance(node, list):
            for index, value in enumerate(node):
                walk(value, pointer + '/' + str(index))

    walk(schema, '#')
    return result


def resolve(schema, ref):
    if not ref.startswith('#/'):
        raise ValueError(f'Unsupported nonlocal schema reference: {ref}')
    node = schema
    for key in ref[2:].split('/'):
        node = node[key.replace('~1', '/').replace('~0', '~')]
    return node


def variants(schema, node, refs=frozenset()):
    if not isinstance(node, dict):
        return
    ref = node.get('$ref')
    if ref and ref not in refs:
        yield from variants(schema, resolve(schema, ref), refs | {ref})
    discriminator = node.get('properties', {}).get('type', {})
    if isinstance(discriminator, dict):
        if isinstance(discriminator.get('const'), str):
            yield discriminator['const'], node
        for value in discriminator.get('enum', []):
            if isinstance(value, str):
                yield value, node
    for keyword in ('oneOf', 'anyOf', 'allOf'):
        for branch in node.get(keyword, []):
            yield from variants(schema, branch, refs)


def variant_fields(schema, node):
    fields = {}

    def walk(current, path, refs):
        if not isinstance(current, dict):
            return
        ref = current.get('$ref')
        if ref and ref not in refs:
            walk(resolve(schema, ref), path, refs | {ref})
        props = current.get('properties', {})
        for name, child in props.items():
            nested = f'{path}.{name}' if path else name
            fields[nested] = name
            walk(child, nested, refs)
        if 'items' in current:
            walk(current['items'], path + '[]', refs)
        additional = current.get('additionalProperties')
        if isinstance(additional, dict):
            walk(additional, path + '.*', refs)
        for keyword in ('oneOf', 'anyOf', 'allOf'):
            for branch in current.get(keyword, []):
                walk(branch, path, refs)

    walk(node, '', frozenset())
    return fields


def protocol_inventory(schema):
    result = {}
    for section, definition in SECTIONS.items():
        types = collections.defaultdict(dict)
        for protocol, variant in variants(schema, schema['$defs'][definition]):
            types[protocol].update(variant_fields(schema, variant))
        result[section] = dict(sorted(types.items()))
    return result


def check_translation(entry, where):
    if not isinstance(entry, dict) or not entry:
        raise ValueError(f'{where}: expected translation object')
    for name, value in entry.items():
        if name not in {'title', 'description'} or not isinstance(value, str) or not value.strip():
            raise ValueError(f'{where}.{name}: expected nonempty title/description string')


def check_catalog(catalog, locale, inventory, protocols):
    if catalog.get('format_version') != 1 or catalog.get('language') != locale:
        raise ValueError('catalog format_version or language mismatch')
    unknown = set(catalog) - {'format_version', 'language', 'common', 'groups', *SECTIONS}
    if unknown:
        raise ValueError(f'unknown catalog sections: {sorted(unknown)}')
    common = catalog.get('common', {})
    if not isinstance(common, dict):
        raise ValueError('common must be an object')
    for key, entry in common.items():
        check_translation(entry, f'common.{key}')
    stale = [f'common.{key}' for key in common if key not in inventory]
    groups = catalog.get('groups', {})
    if not isinstance(groups, dict) or any(not isinstance(v, str) or not v.strip() for v in groups.values()):
        raise ValueError('groups must map keys to nonempty strings')
    for section in SECTIONS:
        entries = catalog.get(section, {})
        if not isinstance(entries, dict):
            raise ValueError(f'{section} must be an object')
        for protocol, entry in entries.items():
            if not isinstance(entry, dict) or set(entry) - {'title', 'description', 'fields'}:
                raise ValueError(f'invalid protocol entry: {section}.{protocol}')
            for k in ('title', 'description'):
                if k in entry:
                    check_translation({k: entry[k]}, f'{section}.{protocol}')
            fields = entry.get('fields', {})
            if not isinstance(fields, dict):
                raise ValueError(f'{section}.{protocol}.fields must be an object')
            known = protocols[section].get(protocol)
            if known is None:
                stale.append(f'{section}.{protocol}')
            for path, translation in fields.items():
                check_translation(translation, f'{section}.{protocol}.fields.{path}')
                if known is not None and path not in known:
                    stale.append(f'{section}.{protocol}.fields.{path}')
    return sorted(stale)


def check_metadata(metadata, inventory, protocols):
    if metadata.get('format_version') != 1:
        raise ValueError('UI metadata format_version mismatch')
    if set(metadata) - {'format_version', 'groups', 'common', *SECTIONS}:
        raise ValueError('unknown UI metadata sections')
    groups = metadata.get('groups', {})
    if not isinstance(groups, dict):
        raise ValueError('UI groups must be an object')
    for key, entry in groups.items():
        if (not isinstance(entry, dict) or set(entry) != {'order'} or
                type(entry['order']) is not int):
            raise ValueError(f'UI group {key}: expected integer order')

    def check(entry, where):
        if not isinstance(entry, dict) or not entry or set(entry) - {'group', 'order', 'editor', 'sensitive'}:
            raise ValueError(f'{where}: invalid UI field metadata')
        if 'group' in entry and (not isinstance(entry['group'], str) or entry['group'] not in groups):
            raise ValueError(f'{where}: unknown group')
        if 'order' in entry and type(entry['order']) is not int:
            raise ValueError(f'{where}: expected integer order')
        if 'editor' in entry and entry['editor'] not in {'text', 'numeric', 'password', 'file', 'boolean', 'enum', 'tag-reference'}:
            raise ValueError(f'{where}: unknown editor')
        if 'sensitive' in entry and type(entry['sensitive']) is not bool:
            raise ValueError(f'{where}: expected boolean sensitive')

    stale = []
    common = metadata.get('common', {})
    if not isinstance(common, dict):
        raise ValueError('UI common must be an object')
    for key, entry in common.items():
        check(entry, f'UI.common.{key}')
        if key not in inventory:
            stale.append(f'UI.common.{key}')
    for section in SECTIONS:
        entries = metadata.get(section, {})
        if not isinstance(entries, dict):
            raise ValueError(f'UI.{section} must be an object')
        for protocol, entry in entries.items():
            if not isinstance(entry, dict) or set(entry) != {'fields'} or not isinstance(entry['fields'], dict):
                raise ValueError(f'UI.{section}.{protocol}: expected fields object')
            known = protocols[section].get(protocol)
            if known is None:
                stale.append(f'UI.{section}.{protocol}')
            for path, field in entry['fields'].items():
                check(field, f'UI.{section}.{protocol}.{path}')
                if known is not None and path not in known:
                    stale.append(f'UI.{section}.{protocol}.{path}')
    return sorted(stale)


def title(entry):
    return entry.get('title') if isinstance(entry, dict) else None


def make_report(schema_path, catalog, locale, metadata):
    schema = load(schema_path)
    inventory = all_properties(schema)
    protocols = protocol_inventory(schema)
    stale = check_catalog(catalog, locale, inventory, protocols)
    stale += check_metadata(metadata, inventory, protocols)
    common = catalog.get('common', {})
    missing = []
    for name, info in sorted(inventory.items()):
        if not title(common.get(name)):
            missing.append({'field': name, 'occurrences': len(info), 'examples': info[:5]})
    missing_protocols = []
    protocol_stats = {}
    for section, types in protocols.items():
        protocol_stats[section] = {}
        for protocol, fields in types.items():
            entry = catalog.get(section, {}).get(protocol, {})
            if not title(entry):
                missing_protocols.append({'section': section, 'type': protocol})
            overrides = entry.get('fields', {})
            missing_paths = sorted(path for path, name in fields.items()
                                   if not (title(overrides.get(path)) or title(common.get(name))))
            protocol_stats[section][protocol] = {'field_paths': len(fields), 'missing_titles': missing_paths}
    return {
        'schema_sha256': hashlib.sha256(schema_path.read_bytes()).hexdigest(),
        'locale': locale,
        'common_fields': len(inventory),
        'translated_common_titles': len(inventory) - len(missing),
        'common_descriptions': sum(1 for name in inventory if common.get(name, {}).get('description')),
        'missing_common_titles': missing,
        'missing_protocol_titles': missing_protocols,
        'protocols': protocol_stats,
        'stale_entries': stale,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=['report', 'check'])
    parser.add_argument('--schema', type=Path, default=APP / 'Schemas/sing-box.schema.json')
    parser.add_argument('--locale', default='ru-RU')
    parser.add_argument('--catalog', type=Path)
    parser.add_argument('--metadata', type=Path, default=APP / 'Metadata/sing-box.ui.json')
    parser.add_argument('--output', type=Path, help='Write report JSON here instead of stdout.')
    parser.add_argument('--require-complete', action='store_true', help='Fail if any common/protocol title is missing.')
    args = parser.parse_args()
    try:
        catalog = load(args.catalog or APP / 'Localization' / f'{args.locale}.json')
        report = make_report(args.schema, catalog, args.locale, load(args.metadata))
        missing = len(report['missing_common_titles']) + len(report['missing_protocol_titles'])
        if args.command == 'report':
            output = json.dumps(report, ensure_ascii=False, indent=2) + '\n'
            if args.output:
                args.output.parent.mkdir(parents=True, exist_ok=True)
                args.output.write_text(output, encoding='utf-8')
            else:
                sys.stdout.write(output)
        else:
            print(f"{args.locale}: {report['translated_common_titles']}/{report['common_fields']} common titles; "
                  f"{len(report['missing_protocol_titles'])} missing protocol titles; "
                  f"{len(report['stale_entries'])} stale entries")
        if args.require_complete and missing:
            return 1
    except (OSError, ValueError, KeyError, TypeError) as error:
        print(f'Localization check failed: {error}', file=sys.stderr)
        return 2
    return 0


if __name__ == '__main__':
    sys.exit(main())
