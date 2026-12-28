grammar Code;
unit: (decl | statement)* EOF;
decl: access ('namespace' path '{' decl* '}'
    | nativeDecl
    | 'enum' ID '{' enumItem (',' enumItem)* ','? '}'
    | shape=('class'|'struct') ID parameters? (':' superclass (',' superclass)*)? '{' (field | constructor | function | macro)* '}'
    | function | macro);
nativeDecl: 'native' ('(' NUMBER ')')? 'struct' ID '{' nativeField+ '}';
nativeField: spec ID ('[' NUMBER ']')? ';';
enumItem: ID ('=' '-'? NUMBER)?;
parameters: '<' parameter (',' parameter)* '>';
parameter: ID (':' (spec | category=('enum'|'native')))?;
typeArgs: '<' spec (',' spec)* '>';
access: ('public'|'private'|'protected'|'global')*;
macro: access ('def' ID parameters? 'as' (spec | literalValue) ';' | DATA_BLOCK);
literalValue: STRING | CHARACTER | NUMBER | 'true' | 'false' | 'null';
spec: term ('|' term)*;
term: atom ('&' atom)*;
atom: '!' atom | ('(' spec ')' | path typeArgs? | nativeConvention? callback) stars+='*'* dimensions*;
nativeConvention: 'native' ('cdecl'|'stdcall'|'win64');
callback: '(' (spec (',' spec)*)? ')' '->' spec;
handler: 'catch' '(' spec ID ')' block;
lambda: '(' (param (',' param)*)? ')' '=>' (expr | block);
dimensions: '[' ']';
field: access spec ID ('=' expr)? ';';
superclass: path typeArgs? ('as' ID)?;
chain: path typeArgs? arguments;
constructor: access ID '(' (param (',' param)*)? ')' (':' chain (',' chain)*)? block;
function: access external? spec ID parameters? '(' (param (',' param)*)? ')' (block | ';');
external: 'extern' STRING STRING? convention=('cdecl'|'stdcall'|'win64'|'&') STRING;
param: spec ID;
path: (ID | 'struct') ('.' ID)*;
block: '{' statement* '}';
arm: ('case' expr (',' expr)* | 'default') ':' statement*;
statement: 'try' block (handler+ ('finally' block)? | 'finally' block) # attempt
         | 'throw' expr? ';' # raise
         | 'foreach' '(' spec? ID 'in' expr ')' block # each
         | 'runtimeError' '(' STRING ',' STRING (',' STRING ',' expr)? (',' STRING ',' expr)? ')' ';' # failure
         | 'switch' '(' expr ')' '{' arm+ '}' # selection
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
    | '(' expr ')'                                     # paren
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
    | op=('-'|'!'|'++'|'--'|'&'|'*') expr                      # unary
    | expr op=('*'|'/'|'%') expr                       # binary
    | expr op=('+'|'-') expr                           # binary
    | expr 'is' spec # inspection
    | expr op=('<'|'<='|'>'|'>=') expr                 # binary
    | expr op=('=='|'!=') expr                         # binary
    | expr op='&&' expr                                # binary
    | expr op='||' expr                                # binary
    ;
arguments: '(' (expr (',' expr)*)? ')';
// Scan entire lines, stopping at the first standalone closing marker.
// Consuming malformed blocks through EOF lets the binder diagnose the opener.
DATA_BLOCK: {Column == 0}? [ \t]* '<<DATA' ~[\n]*
    ('\n' (~[\n]* '\n')*? ([ \t]* '<<EOF' [ \t]* '\r'? ('\n' | EOF) | ~[\n]* EOF) | EOF);
ID: [a-zA-Z_] [a-zA-Z_0-9]*;
NUMBER: [0-9]+ ('.' [0-9]+)? ([fFL]|[uU][lL]?)?;
fragment ESC: '\\' ["\\nrt];
STRING: '"' (~["\\\r\n\u0000] | ESC)* '"';
CHARACTER: '\'' (~['\\\r\n\u0000] | ESC | '\\\'') '\'';
COMMENT: ('//' ~[\r\n]* | '/*' .*? '*/') -> skip;
WS: ([ \r\t]+ | '\n') -> skip;
