"""The canonical JSON form behind every hash vector, written without product code."""
import json


def quote(value):
    result = '"'
    for char in value:
        code = ord(char)
        if 0xd800 <= code <= 0xdfff:
            raise ValueError('Raw JSON fixture strings cannot contain unpaired surrogate code units')
        if char == '\\':
            result += '\\\\'
        elif code in {8, 9, 10, 12, 13}:
            result += '\\' + {8: 'b', 9: 't', 10: 'n', 12: 'f', 13: 'r'}[code]
        elif code < 32 or code >= 127 or code in {34, 38, 39, 43, 60, 62, 96}:
            if code > 0xffff:
                code -= 0x10000
                result += '\\u%04X\\u%04X' % (0xd800 + (code >> 10), 0xdc00 + (code & 1023))
            else:
                result += '\\u%04X' % code
        else:
            result += char
    return result + '"'


class Number(str):
    pass


def load_json(raw):
    def unique_members(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError('Duplicate JSON names require a token-preserving fixture generator')
            result[key] = value
        return result
    value = json.loads(raw, parse_int=Number, parse_float=Number, object_pairs_hook=unique_members)
    canonical(value)  # Validate raw string/name code units before any output is written.
    return value


def canonical(value):
    if isinstance(value, Number):
        mantissa, *exponent = value.lower().split('e')
        power = int(exponent[0]) if exponent else 0
        negative = mantissa.startswith('-')
        mantissa = mantissa.lstrip('-')
        fraction = len(mantissa.split('.')[1]) if '.' in mantissa else 0
        digits = mantissa.replace('.', '').lstrip('0')
        if not digits:
            return '0'
        coefficient = digits.rstrip('0')
        return ('-' if negative else '') + coefficient + 'e' + str(power + len(digits) - len(coefficient) - fraction)
    if value is None:
        return 'null'
    if isinstance(value, bool):
        return str(value).lower()
    if isinstance(value, str):
        return quote(value)
    if isinstance(value, list):
        return '[' + ','.join(canonical(item) for item in value) + ']'
    return '{' + ','.join(quote(key) + ':' + canonical(value[key]) for key in sorted(value, key=lambda key: key.encode('utf-8'))) + '}'
