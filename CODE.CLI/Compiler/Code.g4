grammar Code;
unit: (decl | statement)* EOF;
decl: 'namespace' path '{' decl* '}'
    | 'class' ID (':' superclass (',' superclass)*)? '{' (field | constructor | function)* '}'
    | 'global'? function;
field: path ID ('=' expr)? ';';
superclass: path ('as' ID)?;
chain: path arguments;
constructor: ID '(' (param (',' param)*)? ')' (':' chain (',' chain)*)? block;
function: external? path ID '(' (param (',' param)*)? ')' (block | ';');
external: 'extern' STRING STRING? convention=('cdecl'|'stdcall'|'win64') STRING;
param: path ID;
path: ID ('.' ID)*;
block: '{' statement* '}';
statement: simple ';'                                  # basic
         | 'return' expr? ';'                          # ret
         | 'if' '(' expr ')' block ('else' block)?     # condition
         | 'while' '(' expr ')' block                  # loop
         | 'do' block 'while' '(' expr ')' ';'         # doLoop
         | 'for' '(' init=simple? ';' expr? ';' update=simple? ')' block # forLoop
         | op=('break'|'continue') ';'                 # transfer
         ;
simple: path ID '=' expr                               # local
      | expr op=('='|'+='|'-='|'*='|'/='|'%=') expr    # assign
      | expr                                            # evaluate
      ;
expr: '(' expr ')'                                     # paren
    | 'new' path arguments                             # construct
    | path arguments                                   # invoke
    | ID                                               # variable
    | (STRING | CHARACTER | NUMBER | 'true' | 'false' | 'null') # literal
    | expr '.' ID arguments?                           # member
    | expr '[' expr ']'                                # index
    | expr op=('++'|'--')                              # postfix
    | op=('-'|'!'|'++'|'--') expr                      # unary
    | expr op=('*'|'/'|'%') expr                       # binary
    | expr op=('+'|'-') expr                           # binary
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
