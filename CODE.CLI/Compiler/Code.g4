grammar Code;

@parser::members {
    // (x)-y and (x)(y) also spell subtraction and callback application.
    // Consult the declaration scan only for these ambiguous token sequences.
    internal HashSet<string> TypeNames { get; init; } = [];

    bool StartsCast()
    {
        if (TokenStream.LA(2) != ID) return true;
        int last = 2;
        while (TokenStream.LT(last+1).Text == "." && TokenStream.LA(last+2) == ID) last += 2;
        if (TokenStream.LT(last+1).Text != ")" || TokenStream.LT(last+2).Text is not ("-" or "(")) return true;
        return TypeNames.Contains(TokenStream.LT(last).Text);
    }
}

unit: (decl | statement)* EOF;
decl: access ('namespace' path '{' decl* '}'
    | nativeDecl
    | 'enum' ID '{' enumItem (',' enumItem)* ','? '}'
    | shape=('class'|'struct') ID parameters? (':' superclass (',' superclass)*)? '{' (field | constructor | function | macro)* '}'
    | function | macro);
nativeDecl: 'native' ('(' expr ')')? nativeShape ID '{' nativeField+ '}';
nativeShape: 'struct' | {TokenStream.LT(1).Text == "union"}? ID;
nativeField: spec ID ('[' expr ']' | ':' width=expr)? ';';
enumItem: ID ('=' expr)?;
parameters: '<' parameter (',' parameter)* '>';
parameter: ID {TypeNames.Add($ID.text);} (':' (spec | category=('enum'|'native')))?;
typeArgs: '<' spec (',' spec)* '>';
access: ('public'|'private'|'protected'|'global')*;
macro: access ('def' ID parameters? 'as' (spec | expr) ';' | DATA_BLOCK);
literalValue: STRING | CHARACTER | NUMBER | 'true' | 'false' | 'null';
spec: term ('|' term)*;
term: atom ('&' atom)*;
atom: '!' atom | ('(' spec ')' | path typeArgs? | nativeConvention? callback) dimensions*;
nativeConvention: 'native' ('cdecl'|'stdcall'|'win64');
callback: '(' (callbackParam (',' callbackParam)*)? ')' '->' spec;
callbackParam: modifier='ref'? spec;
handler: 'catch' '(' spec ID ')' block;
lambda: '(' (param (',' param)*)? ')' '=>' (expr | block);
dimensions: '[' ']';
field: access spec ID ('=' expr)? ';';
superclass: path typeArgs? ('as' ID)?;
chain: path typeArgs? arguments;
constructor: access ID '(' (param (',' param)*)? ')' (':' chain (',' chain)*)? block;
function: access external? spec ID parameters? '(' (param (',' param)* (',' variadic='...')?)? ')' (block | ';');
external: 'extern' STRING STRING? convention=('cdecl'|'stdcall'|'win64'|'&') STRING;
param: modifier='ref'? spec ID;
path: (ID | 'struct') ('.' ID)*;
block: '{' statement* '}';
arm: ('case' expr (',' expr)* | 'default') ':' statement*;
statement: {TokenStream.LT(1).Text == "defer"}? ID block # deferred
    | 'try' block (handler+ ('finally' block)? | 'finally' block) # attempt
         | 'throw' expr? ';' # raise
         | 'foreach' '(' spec? ID 'in' expr ')' block # each
         | 'runtimeError' '(' STRING ',' STRING (',' STRING ',' expr)? (',' STRING ',' expr)? ')' ';' # failure
         | 'switch' '(' expr ')' '{' arm+ '}' # selection
         | BDSM_BLOCK # hardware
         | macro # aliasStatement
         | simple ';'                                  # basic
         | 'return' expr? ';'                          # ret
         | 'if' '(' expr ')' block ('else' block)?     # condition
         | 'while' '(' expr ')' block                  # loop
         | 'do' block 'while' '(' expr ')' ';'         # doLoop
         | 'for' '(' init=simple? ';' expr? ';' update=simple? ')' block # forLoop
         | op=('break'|'continue') ';'                 # transfer
         ;
simple: spec ID # uninitialized
      | spec ID '=' expr                               # local
      | expr op=('='|'+='|'-='|'*='|'/='|'%=') expr    # assign
      | expr                                            # evaluate
      ;
initializer: '{' (assignment (',' assignment)* ','?)? '}';
assignment: ID '=' expr;
expr: measure=('sizeof'|'alignof'|'offsetof') '(' spec (',' ID)? ')' # layout
    | lambda # anonymous
    | '[' (expr (',' expr)* ','?)? ']' # arrayLiteral
    | 'new' atom '[' expr ']' dimensions* # arrayNew
    | 'new' path typeArgs? (arguments | initializer)                             # construct
    | path typeArgs? arguments                                   # invoke
    | ID                                               # variable
    | literalValue # literal
    | expr '.' ID (typeArgs? arguments)?                           # member
    | expr arguments # apply
    | expr '[' expr ']'                                # index
    | expr op=('++'|'--')                              # postfix
    | {StartsCast()}? '(' spec ')' expr # cast
    | '(' expr ')' # paren
    | 'ref' expr # referenceArg
    | op=('-'|'!'|'~'|'++'|'--'|'@'|'volatile') expr                      # unary
    | expr op=('*'|'/'|'%') expr                       # binary
    | expr op=('+'|'-') expr                           # binary
    | expr (op='<' '<' | op='>' '>') expr # binary
    | expr 'is' spec # inspection
    | expr op=('<'|'<='|'>'|'>=') expr                 # binary
    | expr op=('=='|'!=') expr                         # binary
    | expr op='&' expr # binary
    | expr op='^' expr # binary
    | expr op='|' expr # binary
    | expr op='&&' expr                                # binary
    | expr op='||' expr                                # binary
    ;
arguments: '(' (expr (',' expr)*)? ')';
// Scan entire lines, stopping at the first standalone closing marker.
// Consuming malformed blocks through EOF lets the binder diagnose the opener.
BDSM_BLOCK: {Column == 0}? [ \t]* '<<BDSM' ~[\n]*
    ('\n' (~[\n]* '\n')*? ([ \t]* '<<EOF' [ \t]* '\r'? ('\n' | EOF) | ~[\n]* EOF) | EOF);
DATA_BLOCK: {Column == 0}? [ \t]* '<<DATA' ~[\n]*
    ('\n' (~[\n]* '\n')*? ([ \t]* '<<EOF' [ \t]* '\r'? ('\n' | EOF) | ~[\n]* EOF) | EOF);
ID: [a-zA-Z_] [a-zA-Z_0-9]*;
fragment DIGITS: [0-9] ('_'? [0-9])*;
fragment INTEGER_SUFFIX: [uU] [lL]? | [lL];
NUMBER: '0' [xX] [0-9a-fA-F] ('_'? [0-9a-fA-F])* INTEGER_SUFFIX?
      | '0' [bB] [01] ('_'? [01])* INTEGER_SUFFIX?
      | DIGITS INTEGER_SUFFIX?
      | DIGITS ('.' DIGITS)? ([eE] [+-]? DIGITS)? [fFdD]?
      ;
fragment ESC: '\\' ["\\nrt];
STRING: '"' (~["\\\r\n\u0000] | ESC)* '"';
CHARACTER: '\'' (~['\\\r\n\u0000] | ESC | '\\\'') '\'';
COMMENT: ('//' ~[\r\n]* | '/*' .*? '*/') -> skip;
WS: ([ \r\t]+ | '\n') -> skip;
