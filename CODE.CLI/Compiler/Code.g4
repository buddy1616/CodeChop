grammar Code;
unit: (decl | statement)* EOF;
decl: access ('namespace' path '{' decl* '}'
    | shape=('class'|'struct') ID (':' superclass (',' superclass)*)? '{' (field | constructor | function | macro)* '}'
    | function | macro);
access: ('public'|'private'|'protected'|'global')*;
macro: access 'def' ID 'as' (spec | literalValue) ';';
literalValue: STRING | CHARACTER | NUMBER | 'true' | 'false' | 'null';
spec: term ('|' term)*;
term: atom ('&' atom)*;
atom: '!' atom | '(' spec ')' | path;
field: access spec ID ('=' expr)? ';';
superclass: path ('as' ID)?;
chain: path arguments;
constructor: access ID '(' (param (',' param)*)? ')' (':' chain (',' chain)*)? block;
function: access external? spec ID '(' (param (',' param)*)? ')' (block | ';');
external: 'extern' STRING STRING? convention=('cdecl'|'stdcall'|'win64') STRING;
param: spec ID;
path: (ID | 'struct') ('.' ID)*;
block: '{' statement* '}';
statement: macro # aliasStatement
         | simple ';'                                  # basic
         | 'return' expr? ';'                          # ret
         | 'if' '(' expr ')' block ('else' block)?     # condition
         | 'while' '(' expr ')' block                  # loop
         | 'do' block 'while' '(' expr ')' ';'         # doLoop
         | 'for' '(' init=simple? ';' expr? ';' update=simple? ')' block # forLoop
         | op=('break'|'continue') ';'                 # transfer
         ;
simple: spec ID '=' expr                               # local
      | expr op=('='|'+='|'-='|'*='|'/='|'%=') expr    # assign
      | expr                                            # evaluate
      ;
expr: '(' expr ')'                                     # paren
    | 'new' path arguments                             # construct
    | path arguments                                   # invoke
    | ID                                               # variable
    | literalValue # literal
    | expr '.' ID arguments?                           # member
    | expr '[' expr ']'                                # index
    | expr op=('++'|'--')                              # postfix
    | op=('-'|'!'|'++'|'--') expr                      # unary
    | expr op=('*'|'/'|'%') expr                       # binary
    | expr op=('+'|'-') expr                           # binary
    | expr 'is' spec # inspection
    | expr op=('<'|'<='|'>'|'>=') expr                 # binary
    | expr op=('=='|'!=') expr                         # binary
    | expr op='&&' expr                                # binary
    | expr op='||' expr                                # binary
    ;
arguments: '(' (expr (',' expr)*)? ')';
ID: [a-zA-Z_] [a-zA-Z_0-9]*;
NUMBER: [0-9]+ ('.' [0-9]+)? [fFL]?;
fragment ESC: '\\' ["\\nrt];
STRING: '"' (~["\\\r\n\u0000] | ESC)* '"';
CHARACTER: '\'' (~['\\\r\n\u0000] | ESC | '\\\'') '\'';
COMMENT: ('//' ~[\r\n]* | '/*' .*? '*/') -> skip;
WS: [ \r\n\t]+ -> skip;
