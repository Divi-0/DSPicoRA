/* DSPicoRA companion: flat C API over rcheevos rc_client. See dspra_shim.h. */
#include "dspra_shim.h"

#include "rc_client.h"
#include "rc_version.h"
#include "rc_api_runtime.h"       /* rc_api_fetch_game_sets_response_t (each set's type) */
#include "rc_client_internal.h"   /* client->game->runtime (memref walk) */
#include "rcheevos/rc_internal.h" /* rc_memrefs_t, rc_modified_memref_t */

#include <stdlib.h>
#include <string.h>

#define DSPRA_MAX_REQUESTS 64
#define DSPRA_MAX_SETS 32

/* what rc_client doesn't keep of each set in the "achievementsets" answer: its type and its own game id */
typedef struct dspra_set_meta_t {
  uint32_t id;
  uint32_t game_id;
  uint8_t type;
} dspra_set_meta_t;

typedef struct dspra_request_t {
  rc_client_server_callback_t callback;
  void* callback_data;
  int32_t id;   /* 0 = free slot */
} dspra_request_t;

struct dspra_t {
  rc_client_t* client;
  void* ctx;
  dspra_read_cb read;
  dspra_http_cb http;
  dspra_event_cb event;
  dspra_log_cb log;
  dspra_done_cb done;
  dspra_entries_cb entries;
  dspra_request_t requests[DSPRA_MAX_REQUESTS];
  int32_t next_request_id;
  /* the AddAddress memrefs the last dspra_get_memrefs found not in use, and the game they belong to */
  const rc_modified_memref_t** unused_pointers;
  int32_t unused_pointer_count;
  const void* unused_game;
  /* dspra_set_groups: what each group of the watch list evaluates, and the game they belong to */
  struct shim_group_t* groups;
  int32_t group_count;
  rc_memref_t** free_memrefs;  /* in use but in no group, with what they are built on: updated in the frames of group 0 */
  int32_t free_count;
  uint8_t* masked_states;      /* per achievement of the game: its trigger state while masked, 0xFF if not masked */
  int32_t masked_state_count;
  rc_lboard_t** masked_lboards; /* per leaderboard of the game: its lboard while masked */
  int32_t masked_lboard_count;
  const void* groups_game;
  /* the last "achievementsets" answer's sets (post_process_game_sets_response) */
  dspra_set_meta_t sets[DSPRA_MAX_SETS];
  int32_t set_count;
};

/* One group of the watch list: the memrefs its achievements and leaderboards read, with the values its last sample left
 * them at (shared memrefs have a value per group), and the ids of those achievements and leaderboards (sorted). */
typedef struct shim_group_t {
  rc_memref_t** memrefs;
  int32_t* indices;            /* the memrefs' indices (as dspra_get_memrefs gives them), ascending */
  rc_memref_value_t* saved;
  int32_t memref_count;
  uint32_t* achievements;
  int32_t achievement_count;
  uint32_t* leaderboards;
  int32_t leaderboard_count;
} shim_group_t;

/* A group that hasn't come for longer than this is evaluated as this many frames. */
#define DSPRA_MAX_GROUP_FRAMES 120

static void free_groups(dspra_t* self);

static void forget_unused(dspra_t* self) {
  free((void*)self->unused_pointers);
  self->unused_pointers = NULL;
  self->unused_pointer_count = 0;
  self->unused_game = NULL;
}

static dspra_t* self_of(const rc_client_t* client) {
  return (dspra_t*)rc_client_get_userdata(client);
}

static uint32_t RC_CCONV shim_read(uint32_t address, uint8_t* buffer, uint32_t num_bytes, rc_client_t* client) {
  dspra_t* self = self_of(client);
  return self && self->read ? self->read(self->ctx, address, buffer, num_bytes) : 0;
}

static void RC_CCONV shim_server_call(const rc_api_request_t* request, rc_client_server_callback_t callback,
                                      void* callback_data, rc_client_t* client) {
  dspra_t* self = self_of(client);
  int i;
  rc_api_server_response_t response;

  for (i = 0; i < DSPRA_MAX_REQUESTS; ++i) {
    if (self->requests[i].id == 0) {
      int32_t id = ++self->next_request_id;
      if (id <= 0)
        id = self->next_request_id = 1;
      self->requests[i].id = id;
      self->requests[i].callback = callback;
      self->requests[i].callback_data = callback_data;
      self->http(self->ctx, id, request->url, request->post_data, request->content_type);
      return;
    }
  }

  /* too many requests in flight: fail this one as a client error so rc_client can retry it */
  memset(&response, 0, sizeof(response));
  response.body = "";
  response.http_status_code = RC_API_SERVER_RESPONSE_RETRYABLE_CLIENT_ERROR;
  callback(&response, callback_data);
}

static void RC_CCONV shim_log(const char* message, const rc_client_t* client) {
  dspra_t* self = self_of(client);
  if (self && self->log)
    self->log(self->ctx, message);
}

static void copy_display(char* dst, const char* src, size_t size) {
  strncpy(dst, src ? src : "", size - 1);
  dst[size - 1] = '\0';
}

static void RC_CCONV shim_event(const rc_client_event_t* event, rc_client_t* client) {
  dspra_t* self = self_of(client);
  dspra_event_t e;
  dspra_scoreboard_t sb;
  dspra_lb_entry_t* top = NULL;
  if (!self || !self->event)
    return;

  memset(&e, 0, sizeof(e));
  e.type = event->type;
  if (event->achievement) {
    e.title = event->achievement->title;
    e.description = event->achievement->description;
    e.badge_url = event->achievement->badge_url;
    e.text = event->achievement->measured_progress;
    e.id = event->achievement->id;
    e.points = event->achievement->points;
    e.measured_percent = event->achievement->measured_percent;
  }
  else if (event->leaderboard) {
    e.title = event->leaderboard->title;
    e.description = event->leaderboard->description;
    e.text = event->leaderboard->tracker_value;
    e.id = event->leaderboard->id;
    if (event->leaderboard_scoreboard) {
      const rc_client_leaderboard_scoreboard_t* s = event->leaderboard_scoreboard;
      uint32_t i;
      memset(&sb, 0, sizeof(sb));
      sb.leaderboard_id = s->leaderboard_id;
      copy_display(sb.submitted_score, s->submitted_score, sizeof(sb.submitted_score));
      copy_display(sb.best_score, s->best_score, sizeof(sb.best_score));
      sb.new_rank = s->new_rank;
      sb.num_entries = s->num_entries;
      if (s->num_top_entries > 0 && s->top_entries)
        top = (dspra_lb_entry_t*)calloc(s->num_top_entries, sizeof(dspra_lb_entry_t));
      if (top) {
        for (i = 0; i < s->num_top_entries; ++i) {
          top[i].user = s->top_entries[i].username;
          copy_display(top[i].display, s->top_entries[i].score, sizeof(top[i].display));
          top[i].rank = s->top_entries[i].rank;
          top[i].index = i + 1;
        }
        sb.top_entries = top;
        sb.num_top_entries = s->num_top_entries;
      }
      e.scoreboard = &sb;
    }
  }
  else if (event->leaderboard_tracker) {
    e.text = event->leaderboard_tracker->display;
    e.id = event->leaderboard_tracker->id;
  }
  else if (event->server_error) {
    e.title = event->server_error->api;
    e.text = event->server_error->error_message;
    e.id = event->server_error->related_id;
  }
  else if (event->subset) {
    e.title = event->subset->title;
    e.badge_url = event->subset->badge_url;
    e.id = event->subset->id;
  }
  self->event(self->ctx, &e);
  free(top);
}

static void RC_CCONV shim_done(int result, const char* error_message, rc_client_t* client, void* userdata) {
  dspra_t* self = self_of(client);
  if (self && self->done)
    self->done(self->ctx, (int32_t)(intptr_t)userdata, result, error_message);
}

/* rc_client keeps each set's id, title and badge, but not its type or game id: remember them from the answer */
static void RC_CCONV shim_game_sets(const rc_api_server_response_t* server_response,
                                    struct rc_api_fetch_game_sets_response_t* response, rc_client_t* client, void* userdata) {
  dspra_t* self = self_of(client);
  uint32_t i;
  (void)server_response;
  (void)userdata;
  if (!self)
    return;
  self->set_count = 0;
  for (i = 0; i < response->num_sets && self->set_count < DSPRA_MAX_SETS; ++i) {
    dspra_set_meta_t* m = &self->sets[self->set_count++];
    m->id = response->sets[i].id;
    m->game_id = response->sets[i].game_id;
    m->type = response->sets[i].type;
  }
}

int32_t dspra_shim_version(void) { return DSPRA_SHIM_VERSION; }

const char* dspra_rcheevos_version(void) { return RCHEEVOS_VERSION_STRING; }

dspra_t* dspra_create(void* ctx, dspra_read_cb read, dspra_http_cb http, dspra_event_cb event, dspra_log_cb log,
                      dspra_done_cb done) {
  dspra_t* self = (dspra_t*)calloc(1, sizeof(dspra_t));
  if (!self)
    return NULL;

  self->ctx = ctx;
  self->read = read;
  self->http = http;
  self->event = event;
  self->log = log;
  self->done = done;

  self->client = rc_client_create(shim_read, shim_server_call);
  if (!self->client) {
    free(self);
    return NULL;
  }
  rc_client_set_userdata(self->client, self);
  rc_client_set_event_handler(self->client, shim_event);
  self->client->callbacks.post_process_game_sets_response = shim_game_sets;
  rc_client_enable_logging(self->client, RC_CLIENT_LOG_LEVEL_INFO, shim_log);
  rc_client_set_hardcore_enabled(self->client, 0); /* starts in Casual; the companion sets the mode (dspra_set_hardcore) */
  return self;
}

void dspra_destroy(dspra_t* self) {
  if (!self)
    return;
  rc_client_destroy(self->client);
  forget_unused(self);
  free_groups(self);
  free(self);
}

void dspra_http_complete(dspra_t* self, int32_t req_id, int32_t http_status, const char* body, int32_t body_length) {
  int i;
  for (i = 0; i < DSPRA_MAX_REQUESTS; ++i) {
    if (self->requests[i].id == req_id) {
      rc_api_server_response_t response;
      rc_client_server_callback_t callback = self->requests[i].callback;
      void* callback_data = self->requests[i].callback_data;
      self->requests[i].id = 0; /* free before the callback: it may start a new request */

      response.body = body ? body : "";
      response.body_length = body ? (size_t)body_length : 0;
      response.http_status_code = http_status;
      callback(&response, callback_data);
      return;
    }
  }
}

int32_t dspra_user_agent_clause(dspra_t* self, char* buffer, int32_t size) {
  return (int32_t)rc_client_get_user_agent_clause(self->client, buffer, (size_t)size);
}

void dspra_set_host(dspra_t* self, const char* host) { rc_client_set_host(self->client, host); }

void dspra_set_hardcore(dspra_t* self, int32_t enabled) { rc_client_set_hardcore_enabled(self->client, enabled); }

void dspra_login_password(dspra_t* self, const char* username, const char* password) {
  rc_client_begin_login_with_password(self->client, username, password, shim_done, (void*)(intptr_t)DSPRA_OP_LOGIN);
}

void dspra_login_token(dspra_t* self, const char* username, const char* token) {
  rc_client_begin_login_with_token(self->client, username, token, shim_done, (void*)(intptr_t)DSPRA_OP_LOGIN);
}

void dspra_logout(dspra_t* self) { rc_client_logout(self->client); }

int32_t dspra_get_user(dspra_t* self, dspra_user_t* out) {
  const rc_client_user_t* user = rc_client_get_user_info(self->client);
  if (!user)
    return 0;
  out->display_name = user->display_name;
  out->username = user->username;
  out->token = user->token;
  out->score = user->score;
  out->score_softcore = user->score_softcore;
  return 1;
}

void dspra_load_game(dspra_t* self, const char* hash) {
  forget_unused(self);
  free_groups(self);
  rc_client_begin_load_game(self->client, hash, shim_done, (void*)(intptr_t)DSPRA_OP_LOAD_GAME);
}

void dspra_unload_game(dspra_t* self) {
  forget_unused(self);
  free_groups(self);
  rc_client_unload_game(self->client);
}

int32_t dspra_get_game(dspra_t* self, dspra_game_t* out) {
  const rc_client_game_t* game = rc_client_get_game_info(self->client);
  rc_client_user_game_summary_t summary;
  if (!game || !rc_client_is_game_loaded(self->client))
    return 0;
  memset(&summary, 0, sizeof(summary));
  rc_client_get_user_game_summary(self->client, &summary);
  out->title = game->title;
  out->hash = game->hash;
  out->badge_url = game->badge_url;
  out->id = game->id;
  out->console_id = game->console_id;
  out->num_achievements = summary.num_core_achievements;
  out->num_unlocked = summary.num_unlocked_achievements;
  out->points_core = summary.points_core;
  out->points_unlocked = summary.points_unlocked;
  out->num_unsupported = summary.num_unsupported_achievements;
  return 1;
}

/* The achievement's index in its game's subsets, counted across all subsets in order. The server sends each set
 * sorted by display order (then id), and rc_client keeps that order in subset->achievements, which the list's
 * entries point into (public_ is the first member of rc_client_achievement_info_t). */
static uint32_t dspra_display_order(const rc_client_t* client, const rc_client_achievement_t* ach, uint32_t* subset_id) {
  const rc_client_subset_info_t* subset;
  uint32_t base = 0;
  *subset_id = 0;
  if (!client->game)
    return 0;
  for (subset = client->game->subsets; subset; subset = subset->next) {
    const rc_client_achievement_info_t* first = subset->achievements;
    const uint32_t n = subset->public_.num_achievements;
    const rc_client_achievement_info_t* info = (const rc_client_achievement_info_t*)ach;
    if (first && info >= first && info < first + n) {
      *subset_id = subset->public_.id;
      return base + (uint32_t)(info - first);
    }
    base += n;
  }
  return base; /* not found: after everything */
}

int32_t dspra_get_achievements(dspra_t* self, dspra_achievement_t* out, int32_t max) {
  rc_client_achievement_list_t* list = rc_client_create_achievement_list(self->client,
      RC_CLIENT_ACHIEVEMENT_CATEGORY_CORE_AND_UNOFFICIAL, RC_CLIENT_ACHIEVEMENT_LIST_GROUPING_LOCK_STATE);
  int32_t count = 0;
  uint32_t b, a;
  if (!list)
    return 0;

  for (b = 0; b < list->num_buckets; ++b) {
    const rc_client_achievement_bucket_t* bucket = &list->buckets[b];
    for (a = 0; a < bucket->num_achievements; ++a, ++count) {
      const rc_client_achievement_t* ach = bucket->achievements[a];
      dspra_achievement_t* o;
      if (count >= max)
        continue;
      o = &out[count];
      o->title = ach->title;
      o->description = ach->description;
      o->badge_url = ach->badge_url;
      o->badge_locked_url = ach->badge_locked_url;
      o->id = ach->id;
      o->points = ach->points;
      o->state = ach->state;
      o->category = ach->category;
      o->bucket = ach->bucket;
      o->unlocked = ach->unlocked;
      o->measured_percent = ach->measured_percent;
      memcpy(o->measured_progress, ach->measured_progress, sizeof(o->measured_progress));
      o->measured_progress[sizeof(o->measured_progress) - 1] = '\0';
      o->display_order = dspra_display_order(self->client, ach, &o->subset_id);
      o->type = ach->type;
      o->rarity = ach->rarity;
      o->rarity_hardcore = ach->rarity_hardcore;
      o->unlock_time = (int64_t)ach->unlock_time;
    }
  }

  /* the strings point into the game data, not the list, so they stay valid until the game is unloaded */
  rc_client_destroy_achievement_list(list);
  return count;
}

/* The leaderboard's index in its game's subsets, as dspra_display_order does it for achievements. */
static uint32_t dspra_leaderboard_order(const rc_client_t* client, const rc_client_leaderboard_t* lb, uint32_t* subset_id) {
  const rc_client_subset_info_t* subset;
  uint32_t base = 0;
  *subset_id = 0;
  if (!client->game)
    return 0;
  for (subset = client->game->subsets; subset; subset = subset->next) {
    const rc_client_leaderboard_info_t* first = subset->leaderboards;
    const uint32_t n = subset->public_.num_leaderboards;
    const rc_client_leaderboard_info_t* info = (const rc_client_leaderboard_info_t*)lb;
    if (first && info >= first && info < first + n) {
      *subset_id = subset->public_.id;
      return base + (uint32_t)(info - first);
    }
    base += n;
  }
  return base;
}

int32_t dspra_get_leaderboards(dspra_t* self, dspra_leaderboard_t* out, int32_t max) {
  rc_client_leaderboard_list_t* list;
  int32_t count = 0;
  uint32_t b, l;
  if (!rc_client_is_game_loaded(self->client))
    return 0;
  list = rc_client_create_leaderboard_list(self->client, RC_CLIENT_LEADERBOARD_LIST_GROUPING_NONE);
  if (!list)
    return 0;

  for (b = 0; b < list->num_buckets; ++b) {
    const rc_client_leaderboard_bucket_t* bucket = &list->buckets[b];
    for (l = 0; l < bucket->num_leaderboards; ++l, ++count) {
      const rc_client_leaderboard_t* lb = bucket->leaderboards[l];
      dspra_leaderboard_t* o;
      if (count >= max)
        continue;
      o = &out[count];
      o->title = lb->title;
      o->description = lb->description;
      o->tracker_value = lb->tracker_value ? lb->tracker_value : "";
      o->id = lb->id;
      o->state = lb->state;
      o->format = lb->format;
      o->lower_is_better = lb->lower_is_better;
      o->display_order = dspra_leaderboard_order(self->client, lb, &o->subset_id);
    }
  }

  /* as with achievements: the strings live in the game data */
  rc_client_destroy_leaderboard_list(list);
  return count;
}

int32_t dspra_get_subsets(dspra_t* self, dspra_subset_t* out, int32_t max) {
  const rc_client_subset_info_t* subset;
  int32_t count = 0;
  if (!rc_client_is_game_loaded(self->client))
    return 0;
  for (subset = self->client->game->subsets; subset; subset = subset->next) {
    dspra_subset_t* o;
    int32_t k;
    if (!subset->active)
      continue;
    if (count >= max) {
      ++count;
      continue;
    }
    o = &out[count++];
    memset(o, 0, sizeof(*o));
    o->title = subset->public_.title ? subset->public_.title : "";
    o->badge_url = subset->public_.badge_url;
    o->id = subset->public_.id;
    o->num_achievements = subset->public_.num_achievements;
    o->num_leaderboards = subset->public_.num_leaderboards;
    /* rc_client puts the core set first; an answer without types (an older server) leaves the rest as bonus sets */
    o->type = subset == self->client->game->subsets ? DSPRA_SET_CORE : DSPRA_SET_BONUS;
    o->game_id = subset == self->client->game->subsets ? self->client->game->public_.id : 0;
    for (k = 0; k < self->set_count; ++k) {
      if (self->sets[k].id == o->id) {
        o->type = self->sets[k].type;
        o->game_id = self->sets[k].game_id;
        break;
      }
    }
  }
  return count;
}

void dspra_set_entries_callback(dspra_t* self, dspra_entries_cb callback) { self->entries = callback; }

static void RC_CCONV shim_entries(int result, const char* error_message, rc_client_leaderboard_entry_list_t* list,
                                  rc_client_t* client, void* userdata) {
  dspra_t* self = self_of(client);
  const int32_t req_id = (int32_t)(intptr_t)userdata;
  dspra_lb_entry_t* rows = NULL;
  uint32_t i, n = 0;

  if (self && self->entries) {
    if (result == RC_OK && list) {
      n = list->num_entries;
      if (n > 0) {
        rows = (dspra_lb_entry_t*)calloc(n, sizeof(dspra_lb_entry_t));
        if (!rows) {
          result = RC_OUT_OF_MEMORY;
          error_message = rc_error_str(RC_OUT_OF_MEMORY);
          n = 0;
        }
      }
      for (i = 0; rows && i < n; ++i) {
        rows[i].user = list->entries[i].user;
        copy_display(rows[i].display, list->entries[i].display, sizeof(rows[i].display));
        rows[i].submitted = (int64_t)list->entries[i].submitted;
        rows[i].rank = list->entries[i].rank;
        rows[i].index = list->entries[i].index;
      }
    }
    self->entries(self->ctx, req_id, result, error_message, rows, (int32_t)n,
                  (result == RC_OK && list) ? list->total_entries : 0,
                  (result == RC_OK && list) ? list->user_index : -1);
  }
  free(rows);
  if (list)
    rc_client_destroy_leaderboard_entry_list(list);
}

void dspra_fetch_leaderboard_entries(dspra_t* self, int32_t req_id, uint32_t leaderboard_id, uint32_t first, uint32_t count) {
  rc_client_begin_fetch_leaderboard_entries(self->client, leaderboard_id, first, count, shim_entries,
                                            (void*)(intptr_t)req_id);
}

void dspra_fetch_leaderboard_entries_around_user(dspra_t* self, int32_t req_id, uint32_t leaderboard_id, uint32_t count) {
  rc_client_begin_fetch_leaderboard_entries_around_user(self->client, leaderboard_id, count, shim_entries,
                                                        (void*)(intptr_t)req_id);
}

int32_t dspra_get_rich_presence(dspra_t* self, char* buffer, int32_t size) {
  if (!rc_client_has_rich_presence(self->client))
    return 0;
  return (int32_t)rc_client_get_rich_presence_message(self->client, buffer, (size_t)size);
}

/* ----- memref walk ----- */

typedef struct memref_slot_t {
  const rc_memref_t* memref;
  int32_t index;
} memref_slot_t;

/* Every memref of the game in output order (plain first, then modified), and a copy sorted by address in memory to
 * turn an operand's memref pointer into its index. */
typedef struct memref_index_t {
  const rc_memref_t** items;
  memref_slot_t* sorted;
  uint8_t* in_use;
  int32_t count;
  int32_t plain_count;
} memref_index_t;

static int compare_slots(const void* a, const void* b) {
  uintptr_t x = (uintptr_t)((const memref_slot_t*)a)->memref;
  uintptr_t y = (uintptr_t)((const memref_slot_t*)b)->memref;
  return x < y ? -1 : x > y ? 1 : 0;
}

static int32_t find_memref(const memref_index_t* index, const rc_memref_t* memref) {
  int32_t lo = 0, hi = index->count - 1;
  while (lo <= hi) {
    int32_t mid = lo + (hi - lo) / 2;
    if (index->sorted[mid].memref == memref)
      return index->sorted[mid].index;
    if ((uintptr_t)index->sorted[mid].memref < (uintptr_t)memref)
      lo = mid + 1;
    else
      hi = mid - 1;
  }
  return -1;
}

/* The memref an operand reads, also through a {recall} of a memref; NULL for constants and the like. */
static const rc_memref_t* operand_memref(const rc_operand_t* operand) {
  if (operand->type == RC_OPERAND_RECALL)
    return rc_operand_type_is_memref(operand->memref_access_type) ? operand->value.memref : NULL;
  return rc_operand_is_memref(operand) ? operand->value.memref : NULL;
}

/* The operand type, with a {recall} of a memref as the access type it reads that memref with. */
static uint32_t operand_type(const rc_operand_t* operand) {
  if (operand->type == RC_OPERAND_RECALL && operand_memref(operand))
    return operand->memref_access_type;
  return operand->type;
}

static void mark_operand(memref_index_t* index, const rc_operand_t* operand) {
  int32_t i;
  const rc_memref_t* memref = operand_memref(operand);
  if (!memref)
    return;
  i = find_memref(index, memref);
  if (i >= 0)
    index->in_use[i] = 1;
}

static void mark_condset(memref_index_t* index, const rc_condset_t* condset) {
  const rc_condition_t* cond;
  for (cond = condset ? condset->conditions : NULL; cond; cond = cond->next) {
    mark_operand(index, &cond->operand1);
    mark_operand(index, &cond->operand2);
  }
}

static void mark_trigger(memref_index_t* index, const rc_trigger_t* trigger) {
  const rc_condset_t* condset;
  if (!trigger)
    return;
  mark_condset(index, trigger->requirement);
  for (condset = trigger->alternative; condset; condset = condset->next)
    mark_condset(index, condset);
}

static void mark_value(memref_index_t* index, const rc_value_t* value) {
  const rc_condset_t* condset;
  for (condset = value ? value->conditions : NULL; condset; condset = condset->next)
    mark_condset(index, condset);
}

static void mark_closure(memref_index_t* index);

/* Called for each unit by walk_units, with index->in_use marking the unit's memrefs (and their parents and modifiers). */
typedef void (*unit_cb)(void* ctx, uint32_t kind, uint32_t id, const memref_index_t* index);

static void unit_begin(memref_index_t* index, unit_cb cb) {
  if (cb)
    memset(index->in_use, 0, (size_t)index->count);
}

static void unit_end(memref_index_t* index, unit_cb cb, void* ctx, uint32_t kind, uint32_t id) {
  if (cb) {
    mark_closure(index);
    cb(ctx, kind, id, index);
  }
}

static int processes_leaderboards(const rc_client_t* client) {
  return client->state.hardcore || client->state.allow_leaderboards_in_softcore;
}

static int leaderboard_runs(const rc_client_leaderboard_info_t* lb) {
  return lb->lboard && lb->public_.state != RC_CLIENT_LEADERBOARD_STATE_INACTIVE &&
         lb->public_.state != RC_CLIENT_LEADERBOARD_STATE_DISABLED;
}

/* What rc_client_do_frame evaluates (rc_client.c of v12.5.0), unit by unit: the ACTIVE achievements of active subsets,
 * their leaderboards that aren't INACTIVE or DISABLED when the mode processes leaderboards at all, and rich presence.
 * With a callback, each unit's memrefs are marked on their own and passed to it; without one, everything is marked
 * into index->in_use, with the parents and modifiers of every marked modified memref. */
static void walk_units(const rc_client_t* client, memref_index_t* index, unit_cb cb, void* ctx) {
  const rc_client_subset_info_t* subset;
  const rc_runtime_richpresence_t* rp = client->game->runtime.richpresence;
  int leaderboards = processes_leaderboards(client);

  for (subset = client->game->subsets; subset; subset = subset->next) {
    uint32_t k;
    if (!subset->active)
      continue;
    for (k = 0; k < subset->public_.num_achievements; ++k) {
      const rc_client_achievement_info_t* a = &subset->achievements[k];
      if (a->public_.state != RC_CLIENT_ACHIEVEMENT_STATE_ACTIVE)
        continue;
      unit_begin(index, cb);
      mark_trigger(index, a->trigger);
      unit_end(index, cb, ctx, DSPRA_UNIT_ACHIEVEMENT, a->public_.id);
    }
    for (k = 0; leaderboards && k < subset->public_.num_leaderboards; ++k) {
      const rc_client_leaderboard_info_t* lb = &subset->leaderboards[k];
      if (!leaderboard_runs(lb))
        continue;
      unit_begin(index, cb);
      mark_trigger(index, &lb->lboard->start);
      mark_trigger(index, &lb->lboard->submit);
      mark_trigger(index, &lb->lboard->cancel);
      mark_value(index, &lb->lboard->value);
      mark_value(index, lb->lboard->progress);
      unit_end(index, cb, ctx, DSPRA_UNIT_LEADERBOARD, lb->public_.id);
    }
  }

  if (rp && rp->richpresence) {
    const rc_richpresence_display_t* display;
    const rc_value_t* value;
    unit_begin(index, cb);
    for (display = rp->richpresence->first_display; display; display = display->next) {
      const rc_richpresence_display_part_t* part;
      mark_trigger(index, &display->trigger);
      for (part = display->display; part; part = part->next)
        mark_operand(index, &part->value);
    }
    for (value = rp->richpresence->values; value; value = value->next)
      mark_value(index, value);
    unit_end(index, cb, ctx, DSPRA_UNIT_RICH_PRESENCE, 0);
  }

  if (!cb)
    mark_closure(index);
}

/* Marks what rc_client_do_frame evaluates (walk_units), all at once. */
static void mark_in_use(const rc_client_t* client, memref_index_t* index) {
  walk_units(client, index, NULL, NULL);
}

/* Marks the parents and modifiers of every marked modified memref: a modified memref comes after its parent and
 * modifier, so one pass from the end reaches every level. */
static void mark_closure(memref_index_t* index) {
  int32_t i;
  for (i = index->count - 1; i >= index->plain_count; --i) {
    const rc_modified_memref_t* m = (const rc_modified_memref_t*)index->items[i];
    if (!index->in_use[i])
      continue;
    mark_operand(index, &m->parent);
    mark_operand(index, &m->modifier);
  }
}

static void free_index(memref_index_t* index) {
  free((void*)index->items);
  free(index->sorted);
  free(index->in_use);
  memset(index, 0, sizeof(*index));
}

/* Every memref of the loaded game in output order, with its in-use mark (mark_in_use). Returns 0 without a game, without
 * memrefs or when memory ran out (index is then empty). */
static int build_index(rc_client_t* client, memref_index_t* index) {
  rc_memrefs_t* memrefs;
  const rc_memref_list_t* list;
  const rc_modified_memref_list_t* mlist;
  int32_t total = 0, i;

  memset(index, 0, sizeof(*index));
  if (!client->game || !client->game->runtime.memrefs)
    return 0;
  memrefs = client->game->runtime.memrefs;

  for (list = &memrefs->memrefs; list; list = list->next)
    total += list->count;
  for (mlist = &memrefs->modified_memrefs; mlist; mlist = mlist->next)
    total += mlist->count;
  if (total == 0)
    return 0;

  index->items = (const rc_memref_t**)malloc(sizeof(rc_memref_t*) * (size_t)total);
  index->sorted = (memref_slot_t*)malloc(sizeof(memref_slot_t) * (size_t)total);
  index->in_use = (uint8_t*)calloc((size_t)total, 1);
  if (!index->items || !index->sorted || !index->in_use) {
    free_index(index);
    return 0;
  }

  for (list = &memrefs->memrefs; list; list = list->next) {
    uint16_t k;
    for (k = 0; k < list->count; ++k)
      index->items[index->count++] = &list->items[k];
  }
  index->plain_count = index->count;
  for (mlist = &memrefs->modified_memrefs; mlist; mlist = mlist->next) {
    uint16_t k;
    for (k = 0; k < mlist->count; ++k)
      index->items[index->count++] = &mlist->items[k].memref;
  }
  for (i = 0; i < index->count; ++i) {
    index->sorted[i].memref = index->items[i];
    index->sorted[i].index = i;
  }
  qsort(index->sorted, (size_t)index->count, sizeof(memref_slot_t), compare_slots);
  mark_in_use(client, index);
  return 1;
}

int32_t dspra_get_memrefs(dspra_t* self, dspra_memref_t* out, int32_t max) {
  rc_client_t* client = self->client;
  memref_index_t index;
  int32_t unused_pointers = 0, i;

  forget_unused(self);
  if (!build_index(client, &index))
    return 0;

  for (i = 0; i < index.count && i < max; ++i) {
    dspra_memref_t* o = &out[i];
    const rc_memref_t* m = index.items[i];
    memset(o, 0, sizeof(*o));
    o->address = m->address;
    o->size = m->value.size;
    o->value_type = m->value.type;
    o->in_use = index.in_use[i];
    if (i < index.plain_count) {
      o->kind = DSPRA_MEMREF_PLAIN;
      o->parent = -1;
      o->modifier_memref = -1;
    }
    else {
      const rc_modified_memref_t* mm = (const rc_modified_memref_t*)m;
      o->kind = DSPRA_MEMREF_MODIFIED;
      o->parent_operand_type = operand_type(&mm->parent);
      o->parent = operand_memref(&mm->parent) ? find_memref(&index, operand_memref(&mm->parent)) : -1;
      o->modifier_type = mm->modifier_type;
      o->modifier_operand_type = operand_type(&mm->modifier);
      o->modifier_memref = operand_memref(&mm->modifier) ? find_memref(&index, operand_memref(&mm->modifier)) : -1;
      o->modifier_const = (mm->modifier.type == RC_OPERAND_CONST) ? mm->modifier.value.num : 0;
      o->parent_const = (mm->parent.type == RC_OPERAND_CONST) ? mm->parent.value.num : 0;
      o->parent_size = mm->parent.size;
      o->modifier_size = mm->modifier.size;
    }
  }

  /* the AddAddress reads rc_client keeps making for nothing in use, for dspra_get_unused_pointer_reads */
  for (i = index.plain_count; i < index.count; ++i)
    if (!index.in_use[i] && ((const rc_modified_memref_t*)index.items[i])->modifier_type == RC_OPERATOR_INDIRECT_READ)
      ++unused_pointers;
  if (unused_pointers > 0) {
    self->unused_pointers = (const rc_modified_memref_t**)malloc(sizeof(rc_modified_memref_t*) * (size_t)unused_pointers);
    if (self->unused_pointers) {
      for (i = index.plain_count; i < index.count; ++i) {
        const rc_modified_memref_t* mm = (const rc_modified_memref_t*)index.items[i];
        if (!index.in_use[i] && mm->modifier_type == RC_OPERATOR_INDIRECT_READ)
          self->unused_pointers[self->unused_pointer_count++] = mm;
      }
    }
  }
  self->unused_game = client->game;

  i = index.count;
  free_index(&index);
  return i;
}

int32_t dspra_get_unused_pointer_reads(dspra_t* self, dspra_read_t* out, int32_t max) {
  int32_t i;
  if (!self->client->game || (const void*)self->client->game != self->unused_game)
    return 0;
  for (i = 0; i < self->unused_pointer_count && i < max; ++i) {
    /* the address rc_get_modified_memref_value read: the parent's value plus the modifier, unsigned */
    const rc_modified_memref_t* m = self->unused_pointers[i];
    rc_typed_value_t value, modifier;
    rc_evaluate_operand(&value, &m->parent, NULL);
    rc_evaluate_operand(&modifier, &m->modifier, NULL);
    rc_typed_value_add(&value, &modifier);
    rc_typed_value_convert(&value, RC_VALUE_TYPE_UNSIGNED);
    out[i].address = value.value.u32;
    out[i].size = m->memref.value.size;
  }
  return self->unused_pointer_count;
}

/* ----- units and groups ----- */

typedef struct units_out_t {
  dspra_unit_t* units;
  int32_t max;
  int32_t count;
  int32_t* memrefs;
  int32_t max_memrefs;
  int32_t memref_count;
} units_out_t;

static void collect_unit(void* ctx, uint32_t kind, uint32_t id, const memref_index_t* index) {
  units_out_t* o = (units_out_t*)ctx;
  int32_t first = o->memref_count, i;
  for (i = 0; i < index->count; ++i) {
    if (!index->in_use[i])
      continue;
    if (o->memrefs && o->memref_count < o->max_memrefs)
      o->memrefs[o->memref_count] = i;
    ++o->memref_count;
  }
  if (o->units && o->count < o->max) {
    dspra_unit_t* u = &o->units[o->count];
    u->kind = kind;
    u->id = id;
    u->first = first;
    u->count = o->memref_count - first;
  }
  ++o->count;
}

int32_t dspra_get_units(dspra_t* self, dspra_unit_t* units, int32_t max, int32_t* memrefs, int32_t max_memrefs,
                        int32_t* total_memrefs) {
  memref_index_t index;
  units_out_t out;
  memset(&out, 0, sizeof(out));
  out.units = units;
  out.max = max;
  out.memrefs = memrefs;
  out.max_memrefs = max_memrefs;
  if (build_index(self->client, &index)) {
    walk_units(self->client, &index, collect_unit, &out);
    free_index(&index);
  }
  if (total_memrefs)
    *total_memrefs = out.memref_count;
  return out.count;
}

typedef struct int_vec_t {
  int32_t* items;
  int32_t count;
  int32_t capacity;
} int_vec_t;

static int vec_push(int_vec_t* v, int32_t value) {
  if (v->count == v->capacity) {
    int32_t capacity = v->capacity ? v->capacity * 2 : 16;
    int32_t* items = (int32_t*)realloc(v->items, sizeof(int32_t) * (size_t)capacity);
    if (!items)
      return 0;
    v->items = items;
    v->capacity = capacity;
  }
  v->items[v->count++] = value;
  return 1;
}

static int compare_i32(const void* a, const void* b) {
  int32_t x = *(const int32_t*)a, y = *(const int32_t*)b;
  return x < y ? -1 : x > y ? 1 : 0;
}

static int compare_u32(const void* a, const void* b) {
  uint32_t x = *(const uint32_t*)a, y = *(const uint32_t*)b;
  return x < y ? -1 : x > y ? 1 : 0;
}

static int compare_unit_groups(const void* a, const void* b) {
  const dspra_unit_group_t* x = (const dspra_unit_group_t*)a;
  const dspra_unit_group_t* y = (const dspra_unit_group_t*)b;
  if (x->kind != y->kind)
    return x->kind < y->kind ? -1 : 1;
  return x->id < y->id ? -1 : x->id > y->id ? 1 : 0;
}

static void free_group_array(shim_group_t* groups, int32_t count) {
  int32_t g;
  for (g = 0; g < count; ++g) {
    free(groups[g].memrefs);
    free(groups[g].indices);
    free(groups[g].saved);
    free(groups[g].achievements);
    free(groups[g].leaderboards);
  }
  free(groups);
}

static void free_groups(dspra_t* self) {
  free_group_array(self->groups, self->group_count);
  free(self->free_memrefs);
  free(self->masked_states);
  free(self->masked_lboards);
  self->groups = NULL;
  self->group_count = 0;
  self->free_memrefs = NULL;
  self->free_count = 0;
  self->masked_states = NULL;
  self->masked_state_count = 0;
  self->masked_lboards = NULL;
  self->masked_lboard_count = 0;
  self->groups_game = NULL;
}

typedef struct groups_build_t {
  dspra_unit_group_t* sorted;  /* the units the companion placed, by kind and id */
  int32_t count;
  int32_t group_count;
  int_vec_t* memrefs;          /* per group: memref indices */
  int_vec_t* sources;          /* per group, parallel to memrefs: the old group of the unit that brought it, or -1 */
  int_vec_t* achievements;     /* per group: achievement ids */
  int_vec_t* leaderboards;     /* per group: leaderboard ids */
  uint8_t* owned;              /* per memref: some group updates it */
  const shim_group_t* old;     /* the groups before (same game), whose values carry over */
  int32_t old_count;
  int failed;
} groups_build_t;

static int has_id(const uint32_t* ids, int32_t count, uint32_t id);

/* The group a unit was in before, or -1. */
static int32_t old_group_of(const groups_build_t* b, uint32_t kind, uint32_t id) {
  int32_t g;
  for (g = 0; g < b->old_count; ++g) {
    const shim_group_t* old = &b->old[g];
    if (kind == DSPRA_UNIT_ACHIEVEMENT ? has_id(old->achievements, old->achievement_count, id)
        : kind == DSPRA_UNIT_LEADERBOARD && has_id(old->leaderboards, old->leaderboard_count, id))
      return g;
  }
  return -1;
}

static void place_unit(void* ctx, uint32_t kind, uint32_t id, const memref_index_t* index) {
  groups_build_t* b = (groups_build_t*)ctx;
  dspra_unit_group_t key;
  const dspra_unit_group_t* found;
  int32_t g, i, source;
  key.kind = kind;
  key.id = id;
  key.group = 0;
  found = (const dspra_unit_group_t*)bsearch(&key, b->sorted, (size_t)b->count, sizeof(key), compare_unit_groups);
  if (!found || found->group < 0 || found->group >= b->group_count)
    return; /* its memrefs stay free: updated in every frame of group 0 */
  g = found->group;
  source = old_group_of(b, kind, id);
  for (i = 0; i < index->count; ++i) {
    if (!index->in_use[i])
      continue;
    b->owned[i] = 1;
    if (!vec_push(&b->memrefs[g], i) || !vec_push(&b->sources[g], source))
      b->failed = 1;
  }
  if (kind == DSPRA_UNIT_ACHIEVEMENT && !vec_push(&b->achievements[g], (int32_t)id))
    b->failed = 1;
  if (kind == DSPRA_UNIT_LEADERBOARD && !vec_push(&b->leaderboards[g], (int32_t)id))
    b->failed = 1;
}

static uint32_t* sorted_ids(int_vec_t* v) {
  if (v->count == 0)
    return NULL;
  qsort(v->items, (size_t)v->count, sizeof(int32_t), compare_u32);
  return (uint32_t*)v->items; /* taken over */
}

static int compare_i64(const void* a, const void* b) {
  int64_t x = *(const int64_t*)a, y = *(const int64_t*)b;
  return x < y ? -1 : x > y ? 1 : 0;
}

/* The value a memref of a new group starts from: the one the old group of its unit last saw (so its next sample
 * compares with that group's last sample, as if the plan hadn't changed), else the value of now. */
static rc_memref_value_t start_value(const groups_build_t* b, const rc_memref_t* memref, int32_t index, int32_t source) {
  rc_memref_value_t value = memref->value;
  if (source >= 0 && source < b->old_count) {
    const shim_group_t* old = &b->old[source];
    const int32_t* found = old->indices
        ? (const int32_t*)bsearch(&index, old->indices, (size_t)old->memref_count, sizeof(int32_t), compare_i32) : NULL;
    if (found) {
      const rc_memref_value_t* saved = &old->saved[found - old->indices];
      value.value = saved->value;
      value.prior = saved->prior;
      value.changed = saved->changed;
    }
  }
  return value;
}

int32_t dspra_set_groups(dspra_t* self, const dspra_unit_group_t* units, int32_t count, int32_t group_count) {
  rc_client_t* client = self->client;
  memref_index_t index;
  groups_build_t b;
  uint8_t* in_use = NULL;
  int64_t* pairs = NULL;
  int32_t g, i, ok = 0, free_count = 0;
  const rc_client_subset_info_t* subset;
  /* the groups before, for their values; freed at the end */
  shim_group_t* old = self->groups;
  int32_t old_count = self->group_count;
  const void* old_game = self->groups_game;

  self->groups = NULL;
  self->group_count = 0;
  free_groups(self);
  if (old_game != (const void*)client->game) {
    free_group_array(old, old_count);
    old = NULL;
    old_count = 0;
  }
  memset(&b, 0, sizeof(b));
  memset(&index, 0, sizeof(index));
  if (!units || count <= 0 || group_count <= 0 || !build_index(client, &index))
    goto done;

  b.count = count;
  b.group_count = group_count;
  b.old = old;
  b.old_count = old_count;
  b.sorted = (dspra_unit_group_t*)malloc(sizeof(dspra_unit_group_t) * (size_t)count);
  b.memrefs = (int_vec_t*)calloc((size_t)group_count, sizeof(int_vec_t));
  b.sources = (int_vec_t*)calloc((size_t)group_count, sizeof(int_vec_t));
  b.achievements = (int_vec_t*)calloc((size_t)group_count, sizeof(int_vec_t));
  b.leaderboards = (int_vec_t*)calloc((size_t)group_count, sizeof(int_vec_t));
  b.owned = (uint8_t*)calloc((size_t)index.count, 1);
  in_use = (uint8_t*)malloc((size_t)index.count);
  self->groups = (shim_group_t*)calloc((size_t)group_count, sizeof(shim_group_t));
  if (!b.sorted || !b.memrefs || !b.sources || !b.achievements || !b.leaderboards || !b.owned || !in_use ||
      !self->groups)
    goto done;
  memcpy(b.sorted, units, sizeof(dspra_unit_group_t) * (size_t)count);
  qsort(b.sorted, (size_t)count, sizeof(dspra_unit_group_t), compare_unit_groups);
  memcpy(in_use, index.in_use, (size_t)index.count); /* everything in use, before walk_units marks unit by unit */

  walk_units(client, &index, place_unit, &b);
  if (b.failed)
    goto done;

  self->group_count = group_count;
  for (g = 0; g < group_count; ++g) {
    shim_group_t* group = &self->groups[g];
    int_vec_t* v = &b.memrefs[g];
    int32_t n = 0;
    /* (index, old group + 1) pairs sorted by index; unique by index, keeping an old group where one unit had one.
     * Index order puts parents before the memrefs built on them. */
    free(pairs);
    pairs = (int64_t*)malloc(sizeof(int64_t) * ((size_t)v->count + 1));
    if (!pairs)
      goto done;
    for (i = 0; i < v->count; ++i)
      pairs[i] = ((int64_t)v->items[i] << 32) | (uint32_t)(b.sources[g].items[i] + 1);
    qsort(pairs, (size_t)v->count, sizeof(int64_t), compare_i64);
    for (i = 0; i < v->count; ++i) {
      if (n > 0 && (int32_t)(pairs[n - 1] >> 32) == (int32_t)(pairs[i] >> 32))
        pairs[n - 1] = pairs[i]; /* the larger source */
      else
        pairs[n++] = pairs[i];
    }
    group->memref_count = n;
    if (n > 0) {
      group->memrefs = (rc_memref_t**)malloc(sizeof(rc_memref_t*) * (size_t)n);
      group->indices = (int32_t*)malloc(sizeof(int32_t) * (size_t)n);
      group->saved = (rc_memref_value_t*)malloc(sizeof(rc_memref_value_t) * (size_t)n);
      if (!group->memrefs || !group->indices || !group->saved)
        goto done;
      for (i = 0; i < n; ++i) {
        int32_t memref_index = (int32_t)(pairs[i] >> 32);
        int32_t source = (int32_t)(uint32_t)pairs[i] - 1;
        group->indices[i] = memref_index;
        group->memrefs[i] = (rc_memref_t*)index.items[memref_index];
        group->saved[i] = start_value(&b, group->memrefs[i], memref_index, source);
      }
    }
    group->achievements = sorted_ids(&b.achievements[g]);
    group->achievement_count = b.achievements[g].count;
    b.achievements[g].items = NULL;
    group->leaderboards = sorted_ids(&b.leaderboards[g]);
    group->leaderboard_count = b.leaderboards[g].count;
    b.leaderboards[g].items = NULL;
  }

  /* the free memrefs and the parents and modifiers they are built on (index.in_use is free for this after walk_units).
   * A pointer that units of other groups read holds the last sample of the group that ran last, and none at all (0)
   * until its own groups ran once: a read behind it would go to the start of RAM, where the stub sent nothing (Pokemon
   * SoulSilver's rich presence, 9 misses on every start). Group 0 updates them from the shadow too, all but its own,
   * which it has just updated (a second update would lose their deltas). Index order puts parents first. */
  for (i = 0; i < index.count; ++i)
    index.in_use[i] = (uint8_t)(in_use[i] && !b.owned[i]);
  mark_closure(&index);
  for (i = 0; i < index.count; ++i)
    if (index.in_use[i] && self->groups[0].indices &&
        bsearch(&i, self->groups[0].indices, (size_t)self->groups[0].memref_count, sizeof(int32_t), compare_i32))
      index.in_use[i] = 0;
  for (i = 0; i < index.count; ++i)
    if (index.in_use[i])
      ++free_count;
  if (free_count > 0) {
    self->free_memrefs = (rc_memref_t**)malloc(sizeof(rc_memref_t*) * (size_t)free_count);
    if (!self->free_memrefs)
      goto done;
    for (i = 0; i < index.count; ++i)
      if (index.in_use[i])
        self->free_memrefs[self->free_count++] = (rc_memref_t*)index.items[i];
  }

  for (subset = client->game->subsets; subset; subset = subset->next) {
    self->masked_state_count += (int32_t)subset->public_.num_achievements;
    self->masked_lboard_count += (int32_t)subset->public_.num_leaderboards;
  }
  self->masked_states = (uint8_t*)malloc((size_t)self->masked_state_count + 1);
  self->masked_lboards = (rc_lboard_t**)malloc(sizeof(rc_lboard_t*) * ((size_t)self->masked_lboard_count + 1));
  if (!self->masked_states || !self->masked_lboards)
    goto done;

  self->groups_game = client->game;
  ok = 1;

done:
  for (g = 0; g < group_count; ++g) {
    if (b.memrefs)
      free(b.memrefs[g].items);
    if (b.sources)
      free(b.sources[g].items);
    if (b.achievements)
      free(b.achievements[g].items);
    if (b.leaderboards)
      free(b.leaderboards[g].items);
  }
  free(b.sorted);
  free(b.memrefs);
  free(b.sources);
  free(b.achievements);
  free(b.leaderboards);
  free(b.owned);
  free(in_use);
  free(pairs);
  free_index(&index);
  free_group_array(old, old_count);
  if (!ok)
    free_groups(self);
  return ok;
}

/* Updates memrefs from the read callback as rc_client_update_memref_values does (a failed read of a plain memref
 * disables what depends on it). first = 0: the shadow hasn't changed since the last update, so plain memrefs take their
 * own value again (no delta). */
static void update_memrefs(rc_client_t* client, rc_memref_t** memrefs, int32_t count, int first, int* invalidated) {
  int32_t i;
  for (i = 0; i < count; ++i) {
    rc_memref_t* m = memrefs[i];
    if (m->value.memref_type == RC_MEMREF_TYPE_MODIFIED_MEMREF) {
      rc_update_memref_value(&m->value,
          rc_get_modified_memref_value((const rc_modified_memref_t*)m, client->state.legacy_peek, client));
      continue;
    }
    if (m->value.type == RC_VALUE_TYPE_NONE)
      continue;
    if (!first) {
      rc_update_memref_value(&m->value, m->value.value);
      continue;
    }
    client->state.processing_memref = m;
    {
      uint32_t value = rc_peek_value(m->address, m->value.size, client->state.legacy_peek, client);
      if (client->state.processing_memref)
        rc_update_memref_value(&m->value, value);
      else
        *invalidated = 1;
    }
    /* cleared again, as rc_client does before its modified memrefs: a failed read behind a pointer disables nothing */
    client->state.processing_memref = NULL;
  }
}

static int has_id(const uint32_t* ids, int32_t count, uint32_t id) {
  return ids && bsearch(&id, ids, (size_t)count, sizeof(uint32_t), compare_u32) != NULL;
}

/* Parks every achievement and leaderboard that isn't the group's, so rc_client_do_frame passes over them: an active
 * trigger as DISABLED (rc_evaluate_trigger then does nothing), a leaderboard without its lboard. */
static void mask_others(dspra_t* self, const shim_group_t* group) {
  rc_client_subset_info_t* subset;
  int32_t a = 0, l = 0;
  for (subset = self->client->game->subsets; subset; subset = subset->next) {
    uint32_t k;
    for (k = 0; k < subset->public_.num_achievements && a < self->masked_state_count; ++k, ++a) {
      rc_client_achievement_info_t* ach = &subset->achievements[k];
      self->masked_states[a] = 0xFF;
      if (!subset->active || !ach->trigger || ach->public_.state != RC_CLIENT_ACHIEVEMENT_STATE_ACTIVE ||
          has_id(group->achievements, group->achievement_count, ach->public_.id))
        continue;
      self->masked_states[a] = ach->trigger->state;
      ach->trigger->state = RC_TRIGGER_STATE_DISABLED;
    }
    for (k = 0; k < subset->public_.num_leaderboards && l < self->masked_lboard_count; ++k, ++l) {
      rc_client_leaderboard_info_t* lb = &subset->leaderboards[k];
      self->masked_lboards[l] = NULL;
      if (!lb->lboard || has_id(group->leaderboards, group->leaderboard_count, lb->public_.id))
        continue;
      self->masked_lboards[l] = lb->lboard;
      lb->lboard = NULL;
    }
  }
}

static void unmask_others(dspra_t* self) {
  rc_client_subset_info_t* subset;
  int32_t a = 0, l = 0;
  for (subset = self->client->game->subsets; subset; subset = subset->next) {
    uint32_t k;
    for (k = 0; k < subset->public_.num_achievements && a < self->masked_state_count; ++k, ++a)
      if (self->masked_states[a] != 0xFF && subset->achievements[k].trigger)
        subset->achievements[k].trigger->state = self->masked_states[a];
    for (k = 0; k < subset->public_.num_leaderboards && l < self->masked_lboard_count; ++k, ++l)
      if (self->masked_lboards[l])
        subset->leaderboards[k].lboard = self->masked_lboards[l];
  }
}

static int evaluates_group(const dspra_t* self, int32_t group_index) {
  const rc_client_t* client = self->client;
  return client->game && client->game == self->groups_game && group_index >= 0 && group_index < self->group_count &&
         !client->game->waiting_for_reset;
}

int32_t dspra_update_group(dspra_t* self, int32_t group_index) {
  rc_client_t* client = self->client;
  shim_group_t* group;
  int32_t i;
  int invalidated = 0;

  if (!evaluates_group(self, group_index))
    return 0;
  group = &self->groups[group_index];

  /* the group's own view: its memrefs as its last sample left them, so deltas compare sample with sample */
  for (i = 0; i < group->memref_count; ++i) {
    rc_memref_value_t* v = &group->memrefs[i]->value;
    v->value = group->saved[i].value;
    v->prior = group->saved[i].prior;
    v->changed = group->saved[i].changed;
  }

  /* the new sample. Only this update reads the shadow, so only it can disable what depends on a memref (before the
   * masks, which would otherwise restore such a trigger's state). */
  update_memrefs(client, group->memrefs, group->memref_count, 1, &invalidated);
  if (group_index == 0)
    update_memrefs(client, self->free_memrefs, self->free_count, 1, &invalidated);
  if (invalidated)
    rc_client_update_active_achievements(client->game);
  return 1;
}

void dspra_evaluate_group(dspra_t* self, int32_t group_index, uint32_t frames) {
  rc_client_t* client = self->client;
  rc_memrefs_t* memrefs;
  rc_memrefs_t none;
  shim_group_t* group;
  uint32_t f;
  int32_t i;
  int invalidated = 0;

  if (!evaluates_group(self, group_index))
    return;
  if (frames < 1)
    frames = 1;
  if (frames > DSPRA_MAX_GROUP_FRAMES)
    frames = DSPRA_MAX_GROUP_FRAMES;
  group = &self->groups[group_index];

  /* rc_client_do_frame without its memref update and with only this group's triggers: the first frame with the new
   * values, the others with the same ones (no deltas) */
  memset(&none, 0, sizeof(none));
  mask_others(self, group);
  memrefs = client->game->runtime.memrefs;
  for (f = 0; f < frames; ++f) {
    if (f > 0) {
      update_memrefs(client, group->memrefs, group->memref_count, 0, &invalidated);
      if (group_index == 0)
        update_memrefs(client, self->free_memrefs, self->free_count, 0, &invalidated);
    }
    client->game->runtime.memrefs = &none;
    rc_client_do_frame(client);
    if (!client->game || client->game != self->groups_game)
      return; /* an event handler unloaded the game: its memory is gone */
    client->game->runtime.memrefs = memrefs;
  }
  unmask_others(self);

  for (i = 0; i < group->memref_count; ++i)
    group->saved[i] = group->memrefs[i]->value;
}

/* Every memref of the game takes the shadow's value, as rc_client_update_memref_values does before a frame. */
static void update_all_memrefs(rc_client_t* client) {
  rc_memrefs_t* memrefs = client->game->runtime.memrefs;
  rc_memref_list_t* list;
  rc_modified_memref_list_t* modified;
  int invalidated = 0;

  for (list = &memrefs->memrefs; list; list = list->next) {
    rc_memref_t* m = list->items;
    const rc_memref_t* stop = m + list->count;
    for (; m < stop; ++m) {
      uint32_t value;
      if (m->value.type == RC_VALUE_TYPE_NONE)
        continue;
      client->state.processing_memref = m;
      value = rc_peek_value(m->address, m->value.size, client->state.legacy_peek, client);
      if (client->state.processing_memref)
        rc_update_memref_value(&m->value, value);
      else
        invalidated = 1;
    }
  }
  client->state.processing_memref = NULL;
  for (modified = &memrefs->modified_memrefs; modified && modified->count; modified = modified->next) {
    rc_modified_memref_t* m = modified->items;
    const rc_modified_memref_t* stop = m + modified->count;
    for (; m < stop; ++m)
      rc_update_memref_value(&m->memref.value, rc_get_modified_memref_value(m, client->state.legacy_peek, client));
  }
  if (invalidated)
    rc_client_update_active_achievements(client->game);
}

static int any_changed(rc_memref_t** memrefs, int32_t count) {
  int32_t i;
  for (i = 0; i < count; ++i)
    if (memrefs[i]->value.changed)
      return 1;
  return 0;
}

static int any_game_memref_changed(rc_client_t* client) {
  rc_memrefs_t* memrefs = client->game->runtime.memrefs;
  rc_memref_list_t* list;
  rc_modified_memref_list_t* modified;
  for (list = &memrefs->memrefs; list; list = list->next) {
    const rc_memref_t* m = list->items;
    const rc_memref_t* stop = m + list->count;
    for (; m < stop; ++m)
      if (m->value.changed)
        return 1;
  }
  for (modified = &memrefs->modified_memrefs; modified && modified->count; modified = modified->next) {
    const rc_modified_memref_t* m = modified->items;
    const rc_modified_memref_t* stop = m + modified->count;
    for (; m < stop; ++m)
      if (m->memref.value.changed)
        return 1;
  }
  return 0;
}

/* Rounds of updates on one sample until no value changes: each round settles one more level of pointers read with
 * their delta (I:d0x..._I:d0x...: the inner delta is the inner pointer's value of the round before). */
#define DSPRA_PRIME_ROUNDS 8

int32_t dspra_prime_group(dspra_t* self, int32_t group_index) {
  rc_client_t* client = self->client;
  int32_t i, round;
  int invalidated = 0;

  if (dspra_update_group(self, group_index)) {
    shim_group_t* group = &self->groups[group_index];
    for (round = 1; round < DSPRA_PRIME_ROUNDS; ++round) {
      if (!any_changed(group->memrefs, group->memref_count) &&
          (group_index != 0 || !any_changed(self->free_memrefs, self->free_count)))
        break;
      update_memrefs(client, group->memrefs, group->memref_count, 1, &invalidated);
      if (group_index == 0)
        update_memrefs(client, self->free_memrefs, self->free_count, 1, &invalidated);
    }
    if (invalidated)
      rc_client_update_active_achievements(client->game);
    for (i = 0; i < group->memref_count; ++i)
      group->saved[i] = group->memrefs[i]->value;
    return 1;
  }
  if (!client->game || client->game->waiting_for_reset)
    return 0;
  for (round = 0; round < DSPRA_PRIME_ROUNDS; ++round) {
    update_all_memrefs(client);
    if (!any_game_memref_changed(client))
      break;
  }
  return 1;
}

void dspra_do_group_frame(dspra_t* self, int32_t group_index, uint32_t frames) {
  if (dspra_update_group(self, group_index))
    dspra_evaluate_group(self, group_index, frames);
  else
    rc_client_do_frame(self->client);
}

void dspra_do_frame(dspra_t* self) { rc_client_do_frame(self->client); }

void dspra_idle(dspra_t* self) { rc_client_idle(self->client); }

void dspra_reset(dspra_t* self) {
  free_groups(self); /* the companion sets them again with the plan it sends after a reset */
  rc_client_reset(self->client);
}
