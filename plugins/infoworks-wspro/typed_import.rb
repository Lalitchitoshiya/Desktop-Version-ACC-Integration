# Typed importer: explicit confirmation and durable single-use claim required.
require 'json'
require 'digest'
require_relative 'target_inspection'
require_relative 'csv_values'
module CCTechTypedImport
  def self.empty_target!(app, expected)
    snapshot = CCTechTargetInspection.snapshot(app)
    raise 'Target identity changed or inspection failed' unless snapshot['identity'] == expected &&
      snapshot['errors'].empty? && !snapshot['tables'].empty?
    raise 'Target is not empty' unless snapshot['tables'].all? { |t| t['rows'] == 0 }
  end

  NODE_TABLES = ['wn_node','wn_fixed_head','wn_reservoir'].freeze
  REQUIRED = {
    'wn_node'=>['node_id','x','y','z'], 'wn_fixed_head'=>['node_id','x','y'],
    'wn_reservoir'=>['node_id','x','y'],
    'wn_pipe'=>['us_node_id','ds_node_id','link_suffix','length','diameter'],
    'wn_pst'=>['us_node_id','ds_node_id','link_suffix'], 'wn_pump'=>['id'],
    'wn_valve_curve'=>['curve_id'], 'wn_prd_curve'=>['curve_id']
  }.freeze
  class CompatibilityError < StandardError
    attr_reader :blockers
    def initialize(blockers)
      @blockers=blockers; super(blockers.join("; "))
    end
  end
  def self.identity_fields(table)
    return ['us_node_id','ds_node_id','link_suffix'] if ['wn_pipe','wn_pst'].include?(table)
    return ['node_id'] if NODE_TABLES.include?(table)
    table=='wn_pump' ? ['id'] : ['curve_id']
  end
  def self.describe(field,depth=0)
    raise 'Destination schema nesting exceeds limit' if depth>4
    children=field.fields if field.respond_to?(:fields)
    {'type'=>field.data_type,'read_only'=>(field.respond_to?(:read_only?) && field.read_only?),
     'fields'=>children ? children.map { |f| [f.name,describe(f,depth+1)] }.to_h : {}}
  end
  def self.convert_field(value,definition,depth=0)
    raise 'Nested structure exceeds limit' if depth>4
    value=CCTechCsvValues.decode(value)
    raise 'Read-only destination field' if definition['read_only']
    return nil if value.nil?
    type=definition['type']
    if type.start_with?('WSStructure')
      raise 'Source structure records missing; re-export and publish with the updated script' unless value.is_a?(Hash) && value['kind']=='structure' && value['rows'].is_a?(Array)
      raise 'Structure exceeds row limit' if value['rows'].length>CCTechCsvValues::LIMIT
      fields=definition['fields']
      raise 'Destination structure schema unavailable' if fields.empty? && !value['rows'].empty?
      rows=value['rows'].map do |row|
        raise 'Structure subfield schema differs from source' unless row.is_a?(Hash) && row.keys.sort==fields.keys.sort
        row.each_with_object({}) { |(key,v),result| result[key]=convert_field(v,fields[key],depth+1) }
      end
      {'kind'=>'structure','rows'=>rows}
    elsif type.start_with?('Array:')
      # Older exports retained numeric array contents but replaced commas with semicolons.
      if value.is_a?(String) && value.start_with?('[')
        value={'kind'=>'array','values'=>JSON.parse(value.tr(';',','))}
      end
      raise 'Numeric array records missing' unless value.is_a?(Hash) && value['kind']=='array' && value['values'].is_a?(Array) && value['values'].length<=CCTechCsvValues::LIMIT
      subtype=type.split(':',2)[1]
      raise 'Unsupported array element type' unless ['Double','Long'].include?(subtype)
      {'kind'=>'array','values'=>value['values'].map { |v| convert(v,subtype) }}
    else
      convert(value,type)
    end
  end
  def self.assign(container,field,value)
    if value.is_a?(Hash) && value['kind']=='structure'
      target=container[field]
      raise "Destination structure unavailable: #{field}" unless target.respond_to?(:length=) && target.respond_to?(:write)
      target.length=value['rows'].length
      value['rows'].each_with_index do |record,index|
        record.sort_by { |name,_| name.end_with?('_flag') ? 1 : 0 }.each { |name,v| assign(target[index],name,v) }
      end
      target.write
    elsif value.is_a?(Hash) && value['kind']=='array'
      container[field]=value['values']
    else
      container[field]=value
    end
  end
  def self.observed(value,expected)
    if expected.is_a?(Hash) && expected['kind']=='structure'
      raise 'Structure row count differs after write' unless value && value.length==expected['rows'].length
      {'kind'=>'structure','rows'=>expected['rows'].each_with_index.map do |record,index|
        record.each_with_object({}) { |(field,v),row| row[field]=observed(value[index][field],v) }
      end}
    elsif expected.is_a?(Hash) && expected['kind']=='array'
      {'kind'=>'array','values'=>value}
    else
      value
    end
  end
  def self.schema(net, tables)
    tables.uniq.sort.each_with_object({}) do |table,result|
      raise "Unknown destination table: #{table}" unless net.table_names.include?(table)
      fields={}
      net.table(table).fields.each do |field|
        raise "Duplicate destination field: #{table}.#{field.name}" if fields.key?(field.name)
        fields[field.name]=describe(field)
      end
      result[table]=fields
    end
  end
  def self.schema_hash(net, plan)
    definitions=schema(net,plan.fetch('rows').map { |r| r.fetch('table') })
    Digest::SHA256.hexdigest(JSON.generate(definitions.map { |t,f| [t,f.sort] })).upcase
  end
  def self.convert(value, type)
    text=value.to_s
    case type
    when 'String','Flag'
      raise 'Expected text value' unless value.is_a?(String)
      raise 'Invalid text/control value' if text.length>65536 || text =~ /[\x00-\x08\x0b\x0c\x0e-\x1f]/
      text
    when 'Double','Single'
      raise 'Invalid numeric syntax' unless text =~ /\A[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z/
      number=Float(text)
      raise 'Nonfinite/out-of-range number' unless number.finite?
      raise 'Numeric underflow' if number==0 && text.split(/[eE]/).first =~ /[1-9]/
      if type=='Single'
        original=number
        number=[number].pack('f').unpack('f').first
        raise 'Single precision underflow' if original!=0 && number==0
        raise 'Single precision overflow' unless number.finite?
      end
      number
    when 'Short','Long'
      raise 'Expected integer' unless text =~ /\A[+-]?[0-9]+\z/
      number=Integer(text,10); bits=type=='Short' ? 16 : 32
      raise 'Integer out of range' unless number.between?(-(2**(bits-1)),2**(bits-1)-1)
      number
    when 'Boolean'
      return true if ['true','1','y','yes'].include?(text.downcase)
      return false if ['false','0','n','no'].include?(text.downcase)
      raise 'Expected explicit Boolean true/false or 1/0'
    else
      raise "Unsupported destination type #{type.inspect}; requires dedicated reconstruction"
    end
  end
  def self.validate_plan!(plan, source, app, expected)
    raise 'Unsupported or blocked import plan' unless plan['mappingVersion'] == 'wspro-structured-v3' &&
      plan['state'] == 'PreflightPassed' && plan['blockers'].is_a?(Array) && plan['blockers'].empty? &&
      plan['unitsPolicy'] == 'Native units and CRS explicitly confirmed for this source and target'
    raise 'Source checksum changed' unless Digest::SHA256.hexdigest(source).upcase == plan['sourceSha256']
    rows=plan.fetch('rows')
    raise 'Zero or excessive rows' unless rows.is_a?(Array) && rows.length.between?(1,100000)
    net=app.current_network
    ['transaction_begin','transaction_rollback','transaction_commit','new_row_object'].each do |method|
      raise "Required WS Pro transaction method unavailable: #{method}" unless net.respond_to?(method)
    end
    definitions=schema(net,rows.map { |entry| entry.fetch('table') })
    errors={}; identities={}; nodes={}
    converted=rows.map do |entry|
      table=entry.fetch('table'); raw=entry.fetch('values'); values={}
      required=REQUIRED.fetch(table) { raise "Unsupported table identity/dependencies: #{table}" }
      required.each { |field| raise "Missing required field: #{table}.#{field}" unless raw.key?(field) }
      raw.each do |field,value|
        begin
          type=definitions[table].fetch(field) { raise 'Field does not exist in the installed WS Pro schema' }
          values[field]=convert_field(value,type)
        rescue StandardError => e
          message="#{table}.#{field}: #{e.message}"
          raise 'Too many distinct destination compatibility errors' if errors.length>=127 && !errors.key?(message)
          errors[message]=(errors[message] || 0)+1
        end
      end
      id_fields=identity_fields(table)
      id_fields.each do |field|
        value=values[field]
        raise "Invalid identity: #{table}.#{field}" unless (field=='link_suffix' && value.is_a?(Integer) && value>=0) || (value.is_a?(String) && !value.empty? && value.length<=128 && value==value.strip)
      end if id_fields.all? { |f| values.key?(f) }
      key=[table]+id_fields.map { |field| values[field] }
      raise 'Duplicate mapped identity' if identities[key]; identities[key]=true
      if NODE_TABLES.include?(table)
        raise 'Duplicate node identity across types' if nodes[values['node_id']]
        nodes[values['node_id']]=true
      elsif ['length','diameter'].all? { |f| values.key?(f) }
        raise 'Nonpositive pipe dimension' unless ['length','diameter'].all? { |f| values[f].is_a?(Numeric) && values[f]>0 }
      end
      {'table'=>table,'key'=>entry['key'],'values'=>values}
    end
    raise CompatibilityError.new(errors.map { |message,count| "#{message} (#{count} rows)" }) unless errors.empty?
    converted.select { |r| ['wn_pipe','wn_pst'].include?(r['table']) }.each do |entry|
      raise 'Unresolved pipe endpoint' unless ['us_node_id','ds_node_id'].all? { |f| nodes[entry['values'][f]] }
    end
    converted.each do |entry|
      field=entry['table']=='wn_pump' ? 'triplets' : ['wn_valve_curve','wn_prd_curve'].include?(entry['table']) ? 'curve' : nil
      if field
        value=entry['values'][field]
        raise "Required structure absent: #{entry['table']}.#{field}" unless value.is_a?(Hash) && value['kind']=='structure' && !value['rows'].empty?
      end
    end
    pumps=converted.select { |r| r['table']=='wn_pump' }.map { |r| r['values']['id'] }
    converted.select { |r| r['table']=='wn_pst' }.each do |station|
      list=station['values']['pumps']
      raise 'Pump station must include structured pump references' unless list.is_a?(Hash) && list['kind']=='structure' && !list['rows'].empty?
      list['rows'].each { |pump| raise 'Unresolved station pump_curve_id' unless pumps.include?(pump['pump_curve_id']) }
    end
    empty_target!(app,expected)
    converted.sort_by { |r| ['wn_pipe','wn_pst'].include?(r['table']) ? 2 : NODE_TABLES.include?(r['table']) ? 1 : 0 }
  end

  def self.run(plan_json, source, app, expected, claim, cancelled, expected_schema=nil)
    # claim must atomically persist ownership and bind exact plan bytes/source/target
    # before any write; returning false prevents execution.
    plan = JSON.parse(plan_json)
    rows = validate_plan!(plan,source,app,expected)
    raise 'Destination schema changed since preflight' if expected_schema && schema_hash(app.current_network,plan)!=expected_schema
    raise 'Cancelled before claim' if cancelled.call
    raise 'Durable import claim refused' unless claim.call(Digest::SHA256.hexdigest(plan_json).upcase,plan['sourceSha256'],expected)
    net = app.current_network
    begun = false; committing = false; rolling_back = false; created = []; counts = {}
    begin
      2.times do |pass|
      empty_target!(app,expected)
      raise 'Cancelled before transaction' if cancelled.call
      begun = true
      net.transaction_begin
      rows.each do |entry|
        raise 'Cancelled during import' if cancelled.call
        raise 'Active target changed during import' unless CCTechTargetInspection.identity(app) == expected
        row = net.new_row_object(entry['table'])
        raise 'Could not create target row' if row.nil?
        # Set flags after their principal values, which may otherwise reset flags.
        entry['values'].sort_by { |field,_| field.end_with?('_flag') ? 1 : 0 }.each do |field,value|
          begin
            assign(row,field,value)
          rescue StandardError => e
            raise "Destination assignment rejected: #{entry['table']}.#{field} (#{e.class})"
          end
        end
        row.write
        created << entry
        counts[entry['table']] = (counts[entry['table']] || 0) + 1
      end
      # Enumerate fresh rows rather than trusting values cached on newly-created objects.
      rows.map { |r| r['table'] }.uniq.each do |table|
        actual = net.row_objects(table)
        expected_rows = rows.select { |r| r['table'] == table }
        raise 'Target count mismatch' unless actual.length == expected_rows.length
        expected_rows.each do |entry|
          ids = identity_fields(table)
          matches = actual.select { |r| ids.all? { |f| r[f] == entry['values'][f] } }
          raise 'Read-back identity mismatch' unless matches.length == 1
          entry['values'].each do |field,value|
            # Compare converted destination values exactly; no unit conversion.
            raise "Read-back mismatch: #{table}.#{field}" unless observed(matches.first[field],value) == value
          end
        end
      end
      snapshot=CCTechTargetInspection.snapshot(app)
      raise 'Unexpected target rows or unreadable table after write' unless snapshot['errors'].empty? &&
        snapshot['tables'].all? { |t| t['rows'] == (counts[t['name']] || 0) }
      raise 'Cancelled before commit' if cancelled.call
      raise 'Active target changed before commit' unless CCTechTargetInspection.identity(app) == expected
      if pass == 0
        rolling_back = true
        net.transaction_rollback
        begun = false
        empty_target!(app,expected)
        rolling_back = false
        created = []; counts = {}
      else
        committing = true
        net.transaction_commit
      end
      end
      {'state'=>'Committed','created'=>counts,'verified'=>counts,'rows'=>created.length}
    rescue StandardError => e
      # An exception during commit cannot prove that a commit did not happen.
      return {'state'=>'OutcomeUnknown','message'=>'Commit or qualification rollback acknowledgement uncertain; do not retry import.'} if committing || rolling_back
      if begun
        begin
          net.transaction_rollback
          empty_target!(app,expected)
          return {'state'=>'RolledBack','message'=>e.message.to_s[0,256],'created'=>{},'verified'=>{}}
        rescue StandardError
          return {'state'=>'OutcomeUnknown','message'=>'Rollback/target restoration could not be verified; do not retry import.'}
        end
      end
      {'state'=>'FailedBeforeWrite','message'=>e.message.to_s[0,256]}
    end
  end
end
