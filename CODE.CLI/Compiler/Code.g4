grammar Code;
unit: (decl | statement)* EOF;
decl: 'namespace' path '{' decl* '}'
    | 'class' ID '{' function* '}'
    | 'global'? function;
function: external? path ID '(' (param (',' param)*)? ')' (block | ';');
external: 'extern' STRING STRING? convention=('cdecl'|'stdcall'|'win64') STRING;
param: path ID;
path: ID ('.' ID)*;
block: '{' statement* '}';
statement: path ID '=' expr ';'                       # local
         | ID ('[' expr ']')? '=' expr ';'            # assign
         | 'return' expr? ';'                         # ret
         | 'if' '(' expr ')' block ('else' block)?    # condition
         | 'while' '(' expr ')' block                 # loop
         | expr ';'                                   # evaluate
         ;
expr: '(' expr ')'                                    # paren
    | 'new' path '(' ')' ('.' ID arguments)?          # construct
    | path arguments                                  # invoke
    | ID '[' expr ']'                                 # index
    | ID                                              # variable
    | (STRING | CHARACTER | NUMBER | 'true' | 'false' | 'null') # literal
    | op=('-'|'!') expr                               # unary
    | expr op=('*'|'/'|'%') expr                      # binary
    | expr op=('+'|'-') expr                          # binary
    | expr op=('<'|'<='|'>'|'>=') expr                # binary
    | expr op=('=='|'!=') expr                        # binary
    ;
arguments: '(' (expr (',' expr)*)? ')';
ID: [a-zA-Z_] [a-zA-Z_0-9]*;
NUMBER: [0-9]+ ('.' [0-9]+)? [fFL]?;
fragment ESC: '\\' ["\\nrt];
STRING: '"' (~["\\\r\n\u0000] | ESC)* '"';
CHARACTER: '\'' (~['\\\r\n\u0000] | ESC | '\\\'') '\'';
COMMENT: ('//' ~[\r\n]* | '/*' .*? '*/') -> skip;
WS: [ \r\n\t]+ -> skip;
