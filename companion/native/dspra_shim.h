/* DSPicoRA companion: flat C API over rcheevos rc_client, for P/Invoke from C#.
 *
 * Why a shim instead of calling rc_client directly from C#:
 *  - rc_client's callbacks pass internal pointers (server callback + data); the shim keeps them and hands C# an id.
 *  - The companion needs the game's memory references (incl. AddAddress chains) to build the DS watch list. rc_client
 *    has no public call for that, so the shim walks rcheevos internals. rcheevos is pinned (v12.5.0) for that reason.
 *  - All structs below are defined here, with fields ordered pointers first, so the C# side has one simple layout.
 *
 * Threading: call everything from one thread (the companion's engine thread). Callbacks run on that thread, from
 * inside the dspra_* call that caused them.
 */
#ifndef DSPRA_SHIM_H
#define DSPRA_SHIM_H

#include <stdint.h>

#ifdef _WIN32
  #define DSPRA_API __declspec(dllexport)
  #define DSPRA_CC __cdecl
#else
  #define DSPRA_API __attribute__((visibility("default")))
  #define DSPRA_CC
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define DSPRA_SHIM_VERSION 4

typedef struct dspra_t dspra_t;

/* One leaderboard entry: a row of a fetched entry list, or one of a scoreboard's top entries (submitted 0 there). */
typedef struct dspra_lb_entry_t {
  const char* user;           /* display name */
  char display[24];           /* the score, formatted as the leaderboard formats it */
  int64_t submitted;          /* unix seconds, 0 if unknown */
  uint32_t rank;
  uint32_t index;             /* 1-based position in the list (ties share a rank, not an index) */
} dspra_lb_entry_t;

/* The server's answer to a leaderboard submit (RC_CLIENT_EVENT_LEADERBOARD_SCOREBOARD). Valid inside the event only. */
typedef struct dspra_scoreboard_t {
  const dspra_lb_entry_t* top_entries;
  char submitted_score[24];
  char best_score[24];
  uint32_t leaderboard_id;
  uint32_t new_rank;
  uint32_t num_entries;
  uint32_t num_top_entries;
} dspra_scoreboard_t;

/* Operations reported through dspra_done_cb. */
enum { DSPRA_OP_LOGIN = 1, DSPRA_OP_LOAD_GAME = 2 };

typedef uint32_t (DSPRA_CC *dspra_read_cb)(void* ctx, uint32_t address, uint8_t* buffer, uint32_t num_bytes);
/* An HTTP request: answer it later (any time, same thread) with dspra_http_complete(req_id, ...). post may be NULL (GET). */
typedef void (DSPRA_CC *dspra_http_cb)(void* ctx, int32_t req_id, const char* url, const char* post, const char* content_type);
typedef void (DSPRA_CC *dspra_log_cb)(void* ctx, const char* message);
typedef void (DSPRA_CC *dspra_done_cb)(void* ctx, int32_t op, int32_t result, const char* error_message);

typedef struct dspra_event_t {
  const char* title;          /* achievement or leaderboard title */
  const char* description;
  const char* badge_url;
  const char* text;           /* measured progress, tracker display or server error message */
  uint32_t type;              /* RC_CLIENT_EVENT_* */
  uint32_t id;                /* achievement, leaderboard or tracker id */
  uint32_t points;
  float measured_percent;
  /* shim version 4: set for RC_CLIENT_EVENT_LEADERBOARD_SCOREBOARD only */
  const dspra_scoreboard_t* scoreboard;
} dspra_event_t;

typedef void (DSPRA_CC *dspra_event_cb)(void* ctx, const dspra_event_t* event);

typedef struct dspra_user_t {
  const char* display_name;
  const char* username;
  const char* token;
  uint32_t score;
  uint32_t score_softcore;
} dspra_user_t;

typedef struct dspra_game_t {
  const char* title;
  const char* hash;
  const char* badge_url;
  uint32_t id;
  uint32_t console_id;
  uint32_t num_achievements;
  uint32_t num_unlocked;
  uint32_t points_core;
  uint32_t points_unlocked;
  uint32_t num_unsupported;
} dspra_game_t;

typedef struct dspra_achievement_t {
  const char* title;
  const char* description;
  const char* badge_url;
  const char* badge_locked_url;
  uint32_t id;
  uint32_t points;
  uint32_t state;             /* RC_CLIENT_ACHIEVEMENT_STATE_* */
  uint32_t category;          /* RC_CLIENT_ACHIEVEMENT_CATEGORY_* */
  uint32_t bucket;            /* RC_CLIENT_ACHIEVEMENT_BUCKET_* */
  uint32_t unlocked;          /* RC_CLIENT_ACHIEVEMENT_UNLOCKED_* */
  float measured_percent;
  char measured_progress[24];
  /* shim version 3: what the RA site's sort orders and rows need */
  uint32_t display_order;     /* position in the set as the server sent it (RA's display order, then id) */
  uint32_t type;              /* RC_CLIENT_ACHIEVEMENT_TYPE_* */
  float rarity;               /* percent of players who unlocked it (any mode); 100 if the server sent none */
  float rarity_hardcore;      /* percent of players who unlocked it in hardcore */
  int64_t unlock_time;        /* unix seconds of the unlock in the current mode, 0 if locked */
} dspra_achievement_t;

/* shim version 4: one leaderboard of the loaded game (rc_client_leaderboard_t plus its place in the set) */
typedef struct dspra_leaderboard_t {
  const char* title;
  const char* description;
  const char* tracker_value;  /* the running attempt's value, "" when none */
  uint32_t id;
  uint32_t state;             /* RC_CLIENT_LEADERBOARD_STATE_* (DISABLED: this client can't evaluate it) */
  uint32_t format;            /* RC_CLIENT_LEADERBOARD_FORMAT_* */
  uint32_t lower_is_better;
  uint32_t display_order;     /* position in the set as the server sent it (RA's display order, then id) */
} dspra_leaderboard_t;

/* The answer to dspra_fetch_leaderboard_entries(_around_user), with the req_id the caller chose. result is RC_OK (0) or
 * an rcheevos error with error_message; entries (num_entries of them) are valid inside the callback only. user_index is
 * the logged-in user's row in entries, -1 if not among them. */
typedef void (DSPRA_CC *dspra_entries_cb)(void* ctx, int32_t req_id, int32_t result, const char* error_message,
                                          const dspra_lb_entry_t* entries, int32_t num_entries, uint32_t total_entries,
                                          int32_t user_index);

/* One memory reference of the loaded game. Plain memrefs come first, then modified memrefs (in rcheevos order, so a
 * parent always has a lower index than its children). */
enum { DSPRA_MEMREF_PLAIN = 0, DSPRA_MEMREF_MODIFIED = 1 };
typedef struct dspra_memref_t {
  uint32_t kind;              /* DSPRA_MEMREF_* */
  uint32_t address;           /* plain: RA address (DS: 0x02000000 + address for main RAM) */
  uint32_t size;              /* RC_MEMSIZE_* of the memref */
  uint32_t value_type;        /* RC_VALUE_TYPE_*; plain memrefs with NONE are not read */
  /* modified only: */
  int32_t parent;             /* index of the parent memref, -1 if the parent isn't a memref */
  uint32_t parent_operand_type;   /* RC_OPERAND_* of the parent operand */
  uint32_t modifier_type;     /* RC_OPERATOR_* (RC_OPERATOR_INDIRECT_READ for AddAddress) */
  uint32_t modifier_operand_type; /* RC_OPERAND_* */
  int32_t modifier_memref;    /* index if the modifier is a memref, else -1 */
  uint32_t modifier_const;    /* the modifier's value if it is a constant */
} dspra_memref_t;

DSPRA_API int32_t DSPRA_CC dspra_shim_version(void);
DSPRA_API const char* DSPRA_CC dspra_rcheevos_version(void);

DSPRA_API dspra_t* DSPRA_CC dspra_create(void* ctx, dspra_read_cb read, dspra_http_cb http, dspra_event_cb event,
                                         dspra_log_cb log, dspra_done_cb done);
DSPRA_API void DSPRA_CC dspra_destroy(dspra_t* self);

DSPRA_API void DSPRA_CC dspra_http_complete(dspra_t* self, int32_t req_id, int32_t http_status, const char* body,
                                            int32_t body_length);
DSPRA_API int32_t DSPRA_CC dspra_user_agent_clause(dspra_t* self, char* buffer, int32_t size);
DSPRA_API void DSPRA_CC dspra_set_host(dspra_t* self, const char* host);
DSPRA_API void DSPRA_CC dspra_set_hardcore(dspra_t* self, int32_t enabled);

DSPRA_API void DSPRA_CC dspra_login_password(dspra_t* self, const char* username, const char* password);
DSPRA_API void DSPRA_CC dspra_login_token(dspra_t* self, const char* username, const char* token);
DSPRA_API void DSPRA_CC dspra_logout(dspra_t* self);
DSPRA_API int32_t DSPRA_CC dspra_get_user(dspra_t* self, dspra_user_t* out);

DSPRA_API void DSPRA_CC dspra_load_game(dspra_t* self, const char* hash);
DSPRA_API void DSPRA_CC dspra_unload_game(dspra_t* self);
DSPRA_API int32_t DSPRA_CC dspra_get_game(dspra_t* self, dspra_game_t* out);
/* Fills up to max entries (core and unofficial); returns the total count. */
DSPRA_API int32_t DSPRA_CC dspra_get_achievements(dspra_t* self, dspra_achievement_t* out, int32_t max);
/* Fills up to max entries (every leaderboard the server didn't hide); returns the total count. */
DSPRA_API int32_t DSPRA_CC dspra_get_leaderboards(dspra_t* self, dspra_leaderboard_t* out, int32_t max);
/* Leaderboard entries from the server (r=lbinfo). Answers come through the callback set here, on the calling thread,
 * once the HTTP answer is passed to dspra_http_complete. */
DSPRA_API void DSPRA_CC dspra_set_entries_callback(dspra_t* self, dspra_entries_cb callback);
/* count entries from rank position first (1-based) */
DSPRA_API void DSPRA_CC dspra_fetch_leaderboard_entries(dspra_t* self, int32_t req_id, uint32_t leaderboard_id,
                                                        uint32_t first, uint32_t count);
/* count entries centred on the logged-in user */
DSPRA_API void DSPRA_CC dspra_fetch_leaderboard_entries_around_user(dspra_t* self, int32_t req_id, uint32_t leaderboard_id,
                                                                    uint32_t count);
DSPRA_API int32_t DSPRA_CC dspra_get_rich_presence(dspra_t* self, char* buffer, int32_t size);
/* Fills up to max entries; returns the total count (0 without a game). */
DSPRA_API int32_t DSPRA_CC dspra_get_memrefs(dspra_t* self, dspra_memref_t* out, int32_t max);

DSPRA_API void DSPRA_CC dspra_do_frame(dspra_t* self);
DSPRA_API void DSPRA_CC dspra_idle(dspra_t* self);
DSPRA_API void DSPRA_CC dspra_reset(dspra_t* self);

#ifdef __cplusplus
}
#endif

#endif
